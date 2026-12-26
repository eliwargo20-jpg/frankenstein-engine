using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.AssetManagement;
using Tessera.Audio;
using Tessera.Core;
using Tessera.Editor.AssetBrowser;
using Tessera.Editor.ProjectManager;
using Tessera.Editor.Sounds;
using Tessera.Projects;
using Tessera.Validation;

namespace Tessera.Editor.Tests;

/// <summary>Hearing a sound in Assets and changing it in the sound window. The computer's sound output is replaced.</summary>
public sealed class SoundWindowTests : IDisposable
{
    private sealed class Output : ISoundOutput
    {
        public AudioClipData? Clip; public bool Repeat, Works = true;
        public bool Play(AudioClipData clip, bool repeat) { if (Works) (Clip, Repeat) = (clip, repeat); return Works; }
        public void Stop() => Clip = null;
        public bool IsPlaying => Clip is not null;
        public double Position { get; set; }
    }

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-sound-" + Guid.NewGuid().ToString("N"));
    private readonly GameProject _project;
    private readonly Output _output = new();

    public SoundWindowTests() { Directory.CreateDirectory(_dir); _project = ProjectCreator.Create(_dir, "Game", "blank"); }
    public void Dispose() => Directory.Delete(_dir, true);

    /// <summary>One second, 1000 frames, each as loud as its number.</summary>
    private AssetEntry Sound(string file = "ramp.wav")
    {
        Directory.CreateDirectory(_project.FullPath("Assets"));
        File.WriteAllBytes(_project.FullPath("Assets/" + file), AudioDecoders.EncodeWav(new AudioClipData(1, 1000, Enumerable.Range(0, 1000).Select(i => (short)i).ToArray())));
        _project.Assets.Refresh(new IssueList(), createMissingMeta: true);
        return _project.Assets.GetByPath("Assets/" + file)!;
    }

    private SoundWindow Open(AssetEntry a)
    {
        var w = new SoundWindow(_project, a, AudioDecoders.Wav(new MemoryStream(File.ReadAllBytes(a.FullPath))), _output);
        w.Show();
        Run();
        return w;
    }

    private static void Run() { for (int i = 0; i < 5; i++) Dispatcher.UIThread.RunJobs(); }
    private static Button Find(Visual w, string label) => w.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == label);
    private static void Click(Visual w, string label) { var b = Find(w, label); Assert.True(b.IsEnabled, label); b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Run(); }
    private static void Until(Func<bool> done) { for (int i = 0; i < 400 && !done(); i++) { Run(); Thread.Sleep(5); } Assert.True(done()); }

    private static void Drag(SoundWindow w, double from, double to)
    {
        var wave = w.GetVisualDescendants().OfType<WaveCanvas>().Single();
        Point At(double part) => wave.TranslatePoint(new Point(wave.Bounds.Width * part, 40), w)!.Value;
        w.MouseDown(At(from), MouseButton.Left);
        w.MouseMove(At(to));
        w.MouseUp(At(to), MouseButton.Left);
        Run();
    }

    [AvaloniaFact]
    public void DragCutUndoAndSave_ChangeTheFile_AndKeepTheOldOne()
    {
        var asset = Sound();
        var before = File.ReadAllBytes(asset.FullPath);
        var w = Open(asset);
        Assert.False(Find(w, "Keep Only This").IsEnabled);
        Assert.False(Find(w, "Save").IsEnabled);
        Drag(w, 0.25, 0.75);
        Click(w, "Keep Only This");
        Assert.InRange(w.Clip.Frames(), 497, 503);
        Assert.InRange(w.Clip.Samples[0], 247, 253);
        Assert.True(w.IsDirty);
        Click(w, "Undo");
        Assert.Equal(1000, w.Clip.Frames());
        Assert.False(w.IsDirty);
        Click(w, "Redo");
        Assert.Equal(before, File.ReadAllBytes(asset.FullPath)); // nothing is written before Save
        Click(w, "Save");
        Until(() => w.Saved is not null);
        Assert.Equal(w.Clip.Samples, SoundFiles.Read(asset.FullPath).Samples);
        var old = ProjectBackups.Find(_project, out _).Single(b => b.Name == "ramp");
        Assert.Equal(before, File.ReadAllBytes(old.Copies[0].File));
        w.Close();
        Assert.False(w.IsVisible);
    }

    [AvaloniaFact]
    public void Changes_ApplyToTheSelection_OrToEverything()
    {
        var w = Open(Sound());
        Click(w, "Louder");
        Assert.Equal(1249, w.Clip.Samples[999]);
        Click(w, "Full Volume");
        Assert.InRange(SoundEdits.Peak(w.Clip, 0, 1000), 0.98, 1);
        Click(w, "Undo"); Click(w, "Undo");
        Click(w, "Fade Out"); // the last quarter
        Assert.Equal((749, 0), (w.Clip.Samples[749], w.Clip.Samples[999]));
        Click(w, "Undo");
        Drag(w, 0.5, 1);
        Click(w, "Quieter");
        Assert.Equal(400, w.Clip.Samples[400]);
        Assert.Equal(799, w.Clip.Samples[999]);
        Click(w, "Undo");
        Click(w, "Select All");
        Click(w, "Backwards");
        Assert.Equal(999, w.Clip.Samples[0]);
        w.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control);
        Run();
        Assert.Equal(0, w.Clip.Samples[0]);
        Click(w, "Cut Out"); // everything: not allowed
        Assert.Equal(1000, w.Clip.Frames());
        Assert.False(w.IsDirty);
        w.Close();
    }

    [AvaloniaFact]
    public void ThePartIsTypedInSeconds_AndPlayed()
    {
        var w = Open(Sound());
        var boxes = w.GetVisualDescendants().OfType<TextBox>().ToList();
        boxes[1].Focus(); boxes[1].Text = "0,6"; boxes[0].Focus(); boxes[0].Text = "0.2"; Find(w, "Play").Focus();
        Run();
        Assert.Equal((200, 600), w.GetVisualDescendants().OfType<WaveCanvas>().Single().Selection);
        w.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        Run();
        Assert.Equal((400, 200), (_output.Clip!.Frames(), _output.Clip.Samples[0]));
        Click(w, "Stop");
        Assert.Null(_output.Clip);
        _output.Works = false;
        Click(w, "Play");
        Assert.Contains(w.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("No sound output") == true);
        w.Close();
    }

    [AvaloniaFact]
    public void OtherFormats_AreSavedAsACopy()
    {
        var asset = Sound();
        var ogg = _project.FullPath("Assets/song.ogg");
        File.WriteAllText(ogg, "x");
        _project.Assets.Refresh(new IssueList(), createMissingMeta: true);
        var w = new SoundWindow(_project, _project.Assets.GetByPath("Assets/song.ogg")!, SoundFiles.Read(asset.FullPath), _output);
        w.Show();
        Run();
        Assert.DoesNotContain(w.GetVisualDescendants().OfType<Button>(), b => b.Content as string == "Save" && b.IsVisible);
        Click(w, "Backwards");
        Click(w, "Save as a Copy");
        Until(() => w.Saved is not null);
        Assert.Equal("Assets/song edited.wav", w.Saved);
        Assert.Equal("x", File.ReadAllText(ogg));
        Assert.Equal(999, SoundFiles.Read(_project.FullPath(w.Saved!)).Samples[0]);
        w.Close();
    }

    [AvaloniaTheory, InlineData(true), InlineData(false)]
    public void ProjectSettings_Turn3DPhysicsOnAndOff(bool before)
    {
        _project.Settings.Physics.Realistic3D = before;
        _project.SaveSettings();
        var owner = new Window();
        owner.Show();
        var done = MainWindow.Dialogs.ProjectSettings(owner, _project);
        Run();
        var w = owner.OwnedWindows.Single();
        var box = w.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Content as string == "3D objects collide the way they are turned, and can tip over and roll");
        Assert.Equal(before, box.IsChecked);
        box.IsChecked = !before;
        Click(w, "Save");
        Assert.True(done.IsCompletedSuccessfully && done.Result);
        Assert.Equal(!before, ProjectSettings.Deserialize(File.ReadAllText(_project.ProjectFilePath), new IssueList())!.Physics.Realistic3D);
        owner.Close();
    }

    [AvaloniaTheory, InlineData(true), InlineData(false)]
    public void ProjectSettings_TurnFastLoopsOnAndOff(bool before)
    {
        _project.Settings.FastLoops = before;
        _project.SaveSettings();
        var owner = new Window();
        owner.Show();
        var done = MainWindow.Dialogs.ProjectSettings(owner, _project);
        Run();
        var w = owner.OwnedWindows.Single();
        var box = w.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Content as string == "Loops that only calculate run at once");
        Assert.Equal(before, box.IsChecked);
        box.IsChecked = !before;
        Click(w, "Save");
        Assert.True(done.IsCompletedSuccessfully && done.Result);
        Assert.Equal(!before, ProjectSettings.Deserialize(File.ReadAllText(_project.ProjectFilePath), new IssueList())!.FastLoops);
        owner.Close();
    }

    [AvaloniaFact]
    public void ClosingWithChanges_Asks()
    {
        var w = Open(Sound());
        Click(w, "Louder");
        w.Close();
        Run();
        Assert.True(w.IsVisible);
        var ask = w.OwnedWindows.Single();
        Click(ask, "Cancel");
        Assert.True(w.IsVisible);
        w.Close();
        Run();
        Click(w.OwnedWindows.Single(), "Don't Save");
        Run();
        Assert.False(w.IsVisible);
        Assert.Null(w.Saved);
    }

    [AvaloniaFact]
    public void TheAssetsTab_PlaysASound_AndOpensTheWindow()
    {
        var asset = Sound();
        var session = new EditorSession(_project, _project.LoadScene(_project.Settings.StartupScene!, new IssueList())!);
        var view = new AssetBrowserView { SoundOutput = _output };
        var host = new Window { Width = 900, Height = 500, Content = view };
        host.Show();
        view.Attach(session);
        view.Show(asset.Id);
        Until(() => view.GetVisualDescendants().OfType<Button>().Any(b => b.Content as string == "Play" && b.IsEnabled));
        Click(view, "Play");
        Assert.Equal(1000, _output.Clip!.Frames());
        SoundWindow? opened = null;
        view.ShowSoundWindow = async (_, w) => { opened = w; w.Show(); Click(w, "Backwards"); await w.SaveAsync(copy: true); w.Close(); };
        Click(view, "Edit Sound…");
        Until(() => opened?.Saved is not null && view.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "ramp edited"));
        // A damaged file says what is wrong instead of playing.
        File.WriteAllText(asset.FullPath, "not a sound");
        view.Show(asset.Id);
        Until(() => view.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("Not a WAV file") == true));
        Assert.False(Find(view, "Play").IsEnabled);
        host.Close();
    }
}
