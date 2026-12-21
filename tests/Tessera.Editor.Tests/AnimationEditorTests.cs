using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.Animation;
using Tessera.AssetManagement;
using Tessera.Editor.Animations;
using Tessera.Editor.ProjectManager;
using Tessera.Editor.VisualScriptEditor;
using Tessera.EntityComponentSystem;
using Tessera.Projects;
using Tessera.SceneManagement;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Editor.Tests;

/// <summary>Making animations: the store, cutting pictures, the timeline and the settings, used through the real views.</summary>
public sealed class AnimationEditorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tessera-anim-" + Guid.NewGuid().ToString("N"));
    private readonly GameProject _project;
    private readonly AnimationStore _store = new();
    private Window _window = new();

    public AnimationEditorTests()
    {
        _project = ProjectCreator.Create(_dir, "Game", "blank");
        AddPicture("hero", 64, 32, 16);
        AddPicture("plain", 64, 16, 0);
        _project.Assets.Refresh(new IssueList(), createMissingMeta: true);
        _store.Attach(_project);
    }

    public void Dispose()
    {
        _window.Close();
        Directory.Delete(_dir, true);
    }

    private void AddPicture(string id, int width, int height, int cell)
    {
        var path = _project.FullPath($"Assets/{id}.png");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var picture = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(width, height))) picture.Save(path);
        File.WriteAllText(path + ".meta", new AssetMeta { Id = id, Type = AssetType.Texture, SliceWidth = cell, SliceHeight = cell }.Serialize());
    }

    private AnimationWorkspace Show()
    {
        var view = new AnimationWorkspace(_store);
        view.Reload();
        // Like in the window: the settings are in a panel on the right.
        var side = new ContentControl { Width = 300, Content = view.SettingsPanel };
        DockPanel.SetDock(side, Dock.Right);
        _window = new Window { Width = 1300, Height = 800, Content = new DockPanel { Children = { side, view } } };
        _window.Show();
        Dispatcher.UIThread.RunJobs();
        return view;
    }

    private T Named<T>(string name) where T : Control => _window.GetVisualDescendants().OfType<T>().First(c => AutomationProperties.GetName(c) == name);
    private Button Labeled(string text) => _window.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == text);
    private static void Click(Button b) { b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs(); }
    private void Type(string field, string text)
    {
        var box = Named<TextBox>(field);
        box.Focus();
        box.Text = text;
        box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        Dispatcher.UIThread.RunJobs();
    }
    private void Drag(Control on, Point from, Point to, RawInputModifiers keys = RawInputModifiers.None)
    {
        Point a = on.TranslatePoint(from, _window)!.Value, b = on.TranslatePoint(to, _window)!.Value;
        _window.MouseMove(a);
        _window.MouseDown(a, MouseButton.Left, keys);
        _window.MouseMove(b);
        _window.MouseUp(b, MouseButton.Left, keys);
        Dispatcher.UIThread.RunJobs();
    }
    private AnimationClip Clip(params int[] frames)
    {
        var clip = _store.Create(_store.Picture("hero")!)!;
        _store.Edit(clip.Id, "Frames", c => c.Frames = frames);
        _store.SaveAll();
        return _store.Get(clip.Id)!;
    }
    private AnimationClip OnDisk(string id) => AnimationLibrary.Load(_project.RootPath, new IssueList()).Get(id)!;

    // ------------------------------------------------------------------------------------------------ frames

    [AvaloniaFact]
    public void FrameChanges_KeepTimesAndEventsWithTheirFrame()
    {
        var clip = new AnimationClip { Id = "a", Name = "A", Texture = "t", Frames = [10, 11, 12, 13], Fps = 10, Durations = [0.1f, 0.5f, 0.1f, 0.1f], Events = [new(1, "hit"), new(3, "end")] };
        Assert.Equal(2, ClipSteps.Move(clip, [0, 1], 4));
        Assert.Equal([12, 13, 10, 11], clip.Frames);
        Assert.Equal([0.1f, 0.1f, 0.1f, 0.5f], clip.Durations!);
        Assert.Equal([new AnimationEvent(1, "end"), new AnimationEvent(3, "hit")], clip.Events);

        ClipSteps.Duplicate(clip, [3]);
        Assert.Equal([12, 13, 10, 11, 11], clip.Frames);
        Assert.Equal(2, clip.Events.Count); // the copy is silent
        Assert.True(ClipSteps.Remove(clip, [0, 3]));
        Assert.Equal([13, 10, 11], clip.Frames);
        Assert.Equal([new AnimationEvent(0, "end")], clip.Events);
        ClipSteps.Reverse(clip, [0, 1, 2]);
        Assert.Equal([11, 10, 13], clip.Frames);
        Assert.Equal([new AnimationEvent(2, "end")], clip.Events);
        Assert.False(ClipSteps.Remove(clip, [0, 1, 2])); // one has to stay
        Assert.Equal(3, clip.FrameCount);
    }

    [AvaloniaFact]
    public void Speed_ScalesOwnTimes_AndEqualTimesAreNotWritten()
    {
        var clip = new AnimationClip { Id = "a", Name = "A", Texture = "t", Frames = [0, 1], Fps = 10 };
        ClipSteps.SetSeconds(clip, [1], 0.4f);
        ClipSteps.SetFps(clip, 20);
        Assert.Equal(0.05, clip.GetStepDuration(0), 4);
        Assert.Equal(0.2, clip.GetStepDuration(1), 4);
        ClipSteps.SetSeconds(clip, [1], 0.05f);
        Assert.Null(clip.Durations);
        ClipSteps.SetEvents(clip, [0], " step, dust ,step,");
        Assert.Equal([new AnimationEvent(0, "step"), new AnimationEvent(0, "dust")], clip.Events);
    }

    // ------------------------------------------------------------------------------------------------ store

    [AvaloniaFact]
    public void NewClips_GetReadableIds_AndCopiesDoNotCollide()
    {
        var clip = _store.Create(_store.Picture("hero")!)!;
        Assert.Equal("hero-2", clip.Id); // the picture has the id "hero"
        Assert.Equal(Enumerable.Range(0, 8), clip.Frames);
        var copy = _store.Duplicate(clip.Id)!;
        Assert.NotEqual(clip.Id, copy.Id);
        Assert.NotEqual(clip.Name, copy.Name);
        Assert.Equal(clip.Frames, OnDisk(copy.Id).Frames);
        Assert.Equal(AssetType.AnimationClip, _project.Assets.Get(copy.Id)!.Type);
        Assert.Equal([0], _store.Create(_store.Picture("plain")!)!.Frames); // not cut yet
        Assert.False(_store.IsDirty);
    }

    [AvaloniaFact]
    public void Edits_CanBeUndone_AndAreWrittenOnlyBySaving()
    {
        var id = Clip(0, 1).Id;
        _store.Edit(id, "Speed", c => ClipSteps.SetFps(c, 3));
        Assert.True(_store.IsDirty);
        Assert.NotEqual(3, OnDisk(id).Fps);
        _store.Undo(id);
        Assert.False(_store.IsDirty);
        _store.Redo(id);
        Assert.True(_store.SaveAll());
        Assert.Equal(3, OnDisk(id).Fps);
    }

    [AvaloniaFact]
    public void Refresh_KeepsUnsavedChanges_AndFollowsMovedFiles()
    {
        var a = Clip(0, 1).Id;
        var b = Clip(2, 3).Id;
        var old = _project.FullPath(_store.PathOf(a)!);
        _store.Edit(a, "Speed", c => ClipSteps.SetFps(c, 3));
        File.Move(old, _project.FullPath("Animations/Moved.anim.json"));
        File.Delete(_project.FullPath(_store.PathOf(b)!));
        _store.Refresh();
        Assert.Equal(3, _store.Get(a)!.Fps);
        Assert.Null(_store.Get(b));
        _store.SaveAll();
        Assert.False(File.Exists(old)); // not written to the old place again
        Assert.Equal(3, OnDisk(a).Fps);
    }

    [AvaloniaFact]
    public void Delete_KeepsACopy_AndDraftsBringEditsBack()
    {
        var id = Clip(0, 1).Id;
        _store.Edit(id, "Speed", c => ClipSteps.SetFps(c, 3));
        var draft = new Draft(_store.PathOf(id)!, _store.Get(id)!.Serialize(), DateTime.Now);
        _store.DiscardChanges();
        Assert.False(_store.IsDirty);
        Assert.True(_store.RestoreDraft(draft));
        Assert.Equal(3, _store.Get(id)!.Fps);
        Assert.True(_store.IsDirty);
        Assert.False(_store.RestoreDraft(draft with { Text = "{ broken" }));

        Assert.True(_store.Delete(id));
        Assert.Null(_store.Get(id));
        Assert.Contains("\"fps\": 3", File.ReadAllText(Directory.GetFiles(Path.Combine(_project.BackupPath, "Deleted"), "*.anim.json").Single()));
    }

    // ------------------------------------------------------------------------------------------------ views

    [AvaloniaFact]
    public void ClickingAndDraggingOnThePicture_AddsFrames()
    {
        var id = Clip(0).Id;
        var view = Show();
        Assert.Equal(8, view.Sheet.Count);
        Drag(view.Sheet, view.Sheet.RectOf(5).Center, view.Sheet.RectOf(5).Center);
        Assert.Equal([0, 5], _store.Get(id)!.Frames);
        Drag(view.Sheet, view.Sheet.RectOf(1).Center, view.Sheet.RectOf(6).Center); // two by two
        Assert.Equal([0, 5, 1, 2, 5, 6], _store.Get(id)!.Frames);
        view.Timeline.Select([0]); // new frames go after the selected one
        view.Sheet.Focus();
        _window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        _window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Equal(7, _store.Get(id)!.FrameCount);
        Assert.Equal(0, _store.Get(id)!.Frames[0]);
        Assert.Equal(5, _store.Get(id)!.Frames[2]);
    }

    [AvaloniaFact]
    public void Timeline_MovesResizesAndRemovesFrames()
    {
        var id = Clip(0, 1, 2, 3).Id;
        var view = Show();
        var t = view.Timeline;
        Drag(t, t.RectOf(0).Center, t.RectOf(2).Center + new Point(10, 0));
        Assert.Equal([1, 2, 0, 3], _store.Get(id)!.Frames);
        Assert.Equal([2], t.Selection);
        var edge = new Point(t.RectOf(1).Right, 50);
        Drag(t, edge, edge + new Point(TimelineCanvas.FrameWidth, 0)); // twice as wide is twice as long
        Assert.Equal(2.0 / _store.Get(id)!.Fps, _store.Get(id)!.GetStepDuration(1), 1);
        Assert.NotNull(_store.Get(id)!.Durations);

        Drag(t, t.RectOf(0).Center, t.RectOf(0).Center);
        Drag(t, t.RectOf(2).Center, t.RectOf(2).Center, RawInputModifiers.Shift);
        Assert.Equal([0, 1, 2], t.Selection);
        _window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        Assert.Equal([3], _store.Get(id)!.Frames);
        _window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        Assert.Equal([3], _store.Get(id)!.Frames);
        Assert.False(Labeled("Remove Frame").IsEnabled);
        _store.Undo(id);
        Assert.Equal([1, 2, 0, 3], _store.Get(id)!.Frames);
    }

    [AvaloniaFact]
    public void Settings_ChangeFrameTimesEventsAndSpeed()
    {
        var id = Clip(0, 1, 2).Id;
        var view = Show();
        view.Timeline.Select([1]);
        Type("Seconds of the selected frames", "0.5");
        Type("Events of the selected frames", "step, dust");
        Assert.Equal(0.5, _store.Get(id)!.GetStepDuration(1), 3);
        Assert.Equal(["dust", "step"], _store.EventNames);
        Type("Frames per second", "abc"); // not a number: put back
        Assert.Equal(_store.Get(id)!.Fps.ToString(System.Globalization.CultureInfo.InvariantCulture), Named<TextBox>("Frames per second").Text);
        Type("Frames per second", "20");
        Assert.Equal(20, _store.Get(id)!.Fps);
        Click(Labeled("Same Time for All"));
        Assert.Null(_store.Get(id)!.Durations);
        view.Timeline.Select([0]);
        Assert.Equal("", Named<TextBox>("Events of the selected frames").Text);
        Assert.Equal(["dust", "step"], _store.EventNames);
    }

    [AvaloniaFact]
    public void CuttingAPicture_AsksWhenOthersUseIt_AndKeepsOtherSettings()
    {
        var clip = _store.Create(_store.Picture("plain")!)!;
        var view = Show();
        view.Select(clip.Id);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("4", Named<TextBox>("Columns").Text); // guessed from the shape
        int cuts = 0, asked = 0;
        view.Settings.PictureCut += () => { cuts++; view.Reload(); };
        view.Settings.UsersOf = _ => ["animation 'Run'"];
        view.Settings.AskCut = text => { asked++; Assert.Contains("'Run'", text); return Task.FromResult(false); };
        Click(Labeled("Cut Picture"));
        Assert.Equal((1, 0), (cuts, asked)); // it was not cut before, so nothing shows other frames
        Assert.Equal(4, _store.CellCount("plain"));

        Named<TextBox>("Columns").Text = "2";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, view.Sheet.Count); // the new lines are shown before they are used
        Assert.Equal(4, _store.CellCount("plain"));
        Click(Labeled("Cut Picture"));
        Assert.Equal((1, 1), (cuts, asked));
        view.Settings.AskCut = _ => Task.FromResult(true);
        Click(Labeled("Cut Picture"));
        Assert.Equal(2, _store.CellCount("plain"));
        _project.Assets.Refresh(new IssueList(), createMissingMeta: false); // read from the file
        var meta = _store.Picture("plain")!.Meta;
        Assert.Equal(("plain", 32, 16), (meta.Id, meta.SliceWidth, meta.SliceHeight));
    }

    [AvaloniaFact]
    public void Preview_PlaysLikeTheGame()
    {
        var id = Clip(0, 1, 2, 3).Id;
        _store.Edit(id, "Speed", c => { ClipSteps.SetFps(c, 10); c.Loop = true; });
        var p = Show().Preview;
        Assert.True(p.Playing);
        p.Go(0);
        Assert.False(p.Playing);
        p.TogglePlay();
        p.Advance(0.25);
        Assert.Equal(2, p.Step);
        p.Advance(0.2);
        Assert.Equal(0, p.Step);
        _store.Edit(id, "Repeat", c => c.Loop = false);
        p.Advance(2);
        Assert.Equal(3, p.Step); // the last frame stays
        Assert.False(p.Playing);
        p.TogglePlay();
        Assert.Equal(0, p.Step);
        p.Go(-1);
        Assert.Equal(3, p.Step);
    }

    [AvaloniaFact]
    public void AMissingPicture_IsExplained_AndNothingBreaks()
    {
        var id = Clip(0, 1).Id;
        _store.Edit(id, "Picture", c => c.Texture = "gone");
        var view = Show();
        Assert.Contains(_window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("missing") == true);
        Assert.Equal(0, view.Sheet.Count);
        _store.Delete(id);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(view.Selected);
        Assert.False(view.Timeline.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public void AnimationBlocks_OfferTheProjectsAnimations()
    {
        Directory.CreateDirectory(_project.FullPath("VisualScripts"));
        File.WriteAllText(_project.FullPath("VisualScripts/A.blocks.json"), """{ "formatVersion": 1, "id": "a", "name": "A", "scripts": [ { "event": { "block": "events.whenGameStarts" }, "position": [40, 40], "body": [ { "block": "animation.play", "inputs": { "clip": "x" } } ] } ] }""");
        var blocks = new BlockWorkspace();
        blocks.Attach(new EditorSession(_project, new Scene("Main")));
        Assert.True(blocks.OpenScriptById("a"));
        _window = new Window { Width = 1000, Height = 600, Content = blocks };
        _window.Show();
        Dispatcher.UIThread.RunJobs();
        LInput Field() => blocks.Canvas.Stacks.SelectMany(s => s.Blocks).SelectMany(b => b.Items).Select(i => i.Input).First(i => i?.Name == "clip")!;
        Assert.Null(blocks.SuggestionMenu(Field(), default)); // nothing to offer: type it
        blocks.Suggestions = kind => kind == BlockSuggestion.AnimationClip ? [("Run  (hero-run)", "hero-run")] : [];
        var menu = blocks.SuggestionMenu(Field(), default)!;
        Assert.Equal(["Run  (hero-run)", "Type It…"], menu.Items.OfType<MenuItem>().Select(i => (string)i.Header!));
        menu.Items.OfType<MenuItem>().First().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal("hero-run", Field().Text);
    }

    // ------------------------------------------------------------------------------------------------ the whole window

    [AvaloniaFact]
    public async Task Window_PutsAnimationsOnObjects_SavesAndUndoes()
    {
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var old = Environment.GetEnvironmentVariable("FRANKENSTEIN_SETTINGS");
        Environment.SetEnvironmentVariable("FRANKENSTEIN_SETTINGS", Path.Combine(_dir, "editor-settings.json"));
        try
        {
            var w = new Tessera.Editor.MainWindow.MainWindow(Directory.GetFiles(_project.RootPath, "*.gameproj").Single()) { Width = 1400, Height = 820 };
            _window = w;
            T Field<T>(string n) => (T)w.GetType().GetField(n, hidden)!.GetValue(w)!;
            w.Show();
            for (int i = 0; i < 100 && Field<EditorSession?>("_session") is null; i++) await Task.Delay(50);
            var (session, store, work) = (Field<EditorSession>("_session"), Field<AnimationStore>("_animations"), Field<AnimationWorkspace>("_animationWorkspace"));
            var hero = session.CreateObject("Hero", null);
            session.Select(hero);
            w.GetType().GetMethod("EditAnimation", hidden)!.Invoke(w, [null]);
            work.Create(store.Picture("hero")!);
            var id = work.Selected!;
            store.Edit(id, "Frames", c => c.Frames = [3, 4]);
            Dispatcher.UIThread.RunJobs();

            Click(Named<Button>("Use on Object"));
            hero = session.Scene.FindByName("Hero")!;
            Assert.Equal(id, hero.GetComponent<SpriteAnimator>()!.Clip.Id);
            Assert.Equal(("hero", 3), (hero.GetComponent<SpriteRenderer>()!.Sprite.Id, hero.GetComponent<SpriteRenderer>()!.Frame));

            int objects = session.Scene.Objects.Count;
            work.Timeline.Focus();
            w.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control); // the animation, not the scene
            Assert.Equal(8, store.Get(id)!.FrameCount);
            Assert.NotNull(session.Scene.FindByName("Hero")!.GetComponent<SpriteAnimator>());
            w.KeyPressQwerty(PhysicalKey.Y, RawInputModifiers.Control);
            Assert.Equal(true, w.GetType().GetProperty("HasUnsavedChanges", hidden)!.GetValue(w));
            work.Timeline.Select([0]);
            w.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
            Assert.Equal([4], store.Get(id)!.Frames);
            Assert.Equal(objects, session.Scene.Objects.Count);
            w.KeyPressQwerty(PhysicalKey.S, RawInputModifiers.Control);
            Assert.Equal([4], OnDisk(id).Frames);
            Assert.False(store.IsDirty);

            Click(Labeled("Add to Scene"));
            Assert.Equal(objects + 1, session.Scene.Objects.Count);
            session.Undo();
            Assert.Equal(objects, session.Scene.Objects.Count);
        }
        finally { Environment.SetEnvironmentVariable("FRANKENSTEIN_SETTINGS", old); }
    }
}
