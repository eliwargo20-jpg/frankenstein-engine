using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Tessera.AssetManagement;
using Tessera.Audio;
using Tessera.Core;
using Tessera.Editor.MainWindow;
using Tessera.Projects;

namespace Tessera.Editor.Sounds;

/// <summary>
/// Changes one sound of the project: cut, louder, quieter, fades and backwards, with undo. Nothing is written before the user saves.
/// Saving keeps the old version in the project's backups. Only .wav files are changed themselves; of others a .wav copy is made.
/// </summary>
public sealed class SoundWindow : Window
{
    private const int MaxSteps = 50;
    /// <summary>Samples that undo may hold together (100 MB), so that a long song doesn't fill the memory.</summary>
    private const long MaxHeldSamples = 50_000_000;

    private readonly GameProject _project;
    private readonly AssetEntry _asset;
    private readonly ISoundOutput _output;
    private readonly WaveCanvas _wave = new() { CanSelect = true, MinHeight = 140 };
    private readonly TextBlock _about = new() { Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _says = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _from = new() { Classes = { "field" }, Width = 70 }, _to = new() { Classes = { "field" }, Width = 70 };
    private readonly CheckBox _repeat = new() { Content = "Repeat", FontSize = 12 };
    private readonly Button _play, _undoButton, _redoButton, _keep, _remove, _save, _copy;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly List<AudioClipData> _undo = [], _redo = [];
    private AudioClipData _clip, _savedClip;
    private double _playsFrom;
    private bool _closing;

    /// <summary>The project-relative path of the file that was saved last, or null.</summary>
    public string? Saved { get; private set; }
    public AudioClipData Clip => _clip;
    public bool IsDirty => !ReferenceEquals(_clip, _savedClip);

    public SoundWindow(GameProject project, AssetEntry asset, AudioClipData clip, ISoundOutput output)
    {
        (_project, _asset, _output) = (project, asset, output);
        _clip = _savedClip = clip;
        Width = 760;
        Height = 440;
        MinWidth = 560;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _play = Make("Play", "Plays the selected part, or everything. Space does the same.", PlayOrStop, accent: true);
        _play.MinWidth = 70;
        _undoButton = Make("Undo", "Takes the last change back (Ctrl+Z)", Undo);
        _redoButton = Make("Redo", "Makes the change again (Ctrl+Y)", Redo);
        _keep = Make("Keep Only This", "Cuts away everything but the selected part", () => Cut(keep: true));
        _remove = Make("Cut Out", "Removes the selected part (Delete)", () => Cut(keep: false));
        _save = Make("Save", "Writes the changes. The version from before stays under File > Restore a Backup.", () => _ = SaveAsync(copy: false), accent: true);
        _copy = Make("Save as a Copy", "Makes a new sound and leaves this one as it is", () => _ = SaveAsync(copy: true));
        _save.IsVisible = IsWav;
        if (!IsWav) _copy.Classes.Add("accent");
        ToolTip.SetTip(_repeat, "Plays it again and again, to hear whether it fits as music.");

        AutomationProperties.SetName(_from, "Selected from second");
        AutomationProperties.SetName(_to, "Selected to second");
        foreach (var box in new[] { _from, _to })
        {
            box.LostFocus += (_, _) => ReadFields();
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { ReadFields(); e.Handled = true; } };
        }
        _wave.SelectionChanged += UpdateState;
        _timer.Tick += (_, _) => Tick();

        var all = Make("Select All", "Selects the whole sound (Ctrl+A)", () => { _wave.Select(0, _clip.Frames()); UpdateState(); });
        var none = Make("Select Nothing", "Then the changes are made to the whole sound", () => { _wave.Select(0, 0); UpdateState(); });
        var body = new DockPanel { Margin = new Thickness(14), LastChildFill = true };
        void Top(Control c) { c.Margin = new Thickness(0, 0, 0, 10); DockPanel.SetDock(c, Dock.Top); body.Children.Add(c); }
        void Bottom(Control c) { c.Margin = new Thickness(0, 10, 0, 0); DockPanel.SetDock(c, Dock.Bottom); body.Children.Add(c); }
        Top(_about);
        var close = Make("Close", "Closes this window", Close);
        var files = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _copy, _save, close } };
        DockPanel.SetDock(files, Dock.Right);
        Bottom(new DockPanel { Children = { files, _says } });
        Bottom(Row(_keep, _remove,
            Make("Louder", "Makes the selected part, or everything, a quarter louder", () => Louder(1.25)),
            Make("Quieter", "Makes the selected part, or everything, a fifth quieter", () => Louder(0.8)),
            Make("Full Volume", "As loud as it can be without crackling", FullVolume),
            Make("Fade In", "Starts silent and gets louder. Without a selection: the first quarter", () => Fade(into: true)),
            Make("Fade Out", "Gets quieter until it is silent. Without a selection: the last quarter", () => Fade(into: false)),
            Make("Backwards", "Turns the selected part, or everything, around", () => Change(c => SoundEdits.Reverse(c, Part.From, Part.To), "Turned around.")),
            _undoButton, _redoButton));
        Bottom(Row(_play, _repeat, Label("Selected from"), _from, Label("to"), _to, Label("seconds"), all, none));
        body.Children.Add(new Border { BorderBrush = Tokens.Border, BorderThickness = new Thickness(1), Child = _wave });
        Content = body;
        AddHandler(KeyDownEvent, OnKeys, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        ShowClip();
        _says.Text = IsWav ? "Drag over the wave to select a part." : $"{Path.GetExtension(asset.FileName)} files can't be saved here, so you make a .wav copy. The original stays as it is.";
    }

    private bool IsWav => Path.GetExtension(_asset.FileName).Equals(".wav", StringComparison.OrdinalIgnoreCase);

    /// <summary>What a change applies to: the selected part, or everything when nothing is selected.</summary>
    private (int From, int To) Part => _wave.Selection is var (f, t) && t > f ? (f, t) : (0, _clip.Frames());

    private static Button Make(string label, string tip, Action click, bool accent = false)
    {
        var b = new Button { Content = label, FontSize = 12, Padding = new Thickness(10, 4), HorizontalContentAlignment = HorizontalAlignment.Center };
        if (accent) b.Classes.Add("accent");
        ToolTip.SetTip(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    private static TextBlock Label(string text) => new() { Text = text, Classes = { "muted" }, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };

    private static WrapPanel Row(params Control[] items)
    {
        var row = new WrapPanel();
        foreach (var c in items) { c.Margin = new Thickness(0, 0, 8, 4); row.Children.Add(c); }
        return row;
    }

    private void OnKeys(object? sender, KeyEventArgs e)
    {
        bool typing = _from.IsFocused || _to.IsFocused, ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (typing) return;
        if (e.Key == Key.Space && !ctrl) PlayOrStop();
        else if (e.Key == Key.Delete && _remove.IsEnabled) Cut(keep: false);
        else if (ctrl && e.Key == Key.Z) { if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) Redo(); else Undo(); }
        else if (ctrl && e.Key == Key.Y) Redo();
        else if (ctrl && e.Key == Key.A) { _wave.Select(0, _clip.Frames()); UpdateState(); }
        else if (ctrl && e.Key == Key.S) _ = SaveAsync(copy: !IsWav);
        else return;
        e.Handled = true;
    }

    // ---------------------------------------------------------------------------------------------- changes

    private void Change(Func<AudioClipData, AudioClipData> change, string says)
    {
        _output.Stop();
        _undo.Add(_clip);
        _redo.Clear();
        while (_undo.Count > MaxSteps || (_undo.Count > 1 && _undo.Sum(c => (long)c.Samples.Length) > MaxHeldSamples)) _undo.RemoveAt(0);
        _clip = change(_clip);
        _says.Text = says;
        ShowClip();
    }

    private void Cut(bool keep)
    {
        var (from, to) = _wave.Selection;
        if (to <= from) return;
        if (!keep && to - from >= _clip.Frames()) { _says.Text = "That would leave nothing of the sound."; return; }
        Change(c => keep ? SoundEdits.Keep(c, from, to) : SoundEdits.Remove(c, from, to), keep ? "Kept only the selected part." : "Cut the selected part out.");
        _wave.Select(0, 0);
        UpdateState();
    }

    private void Louder(double by)
    {
        var (from, to) = Part;
        bool crackles = by > 1 && SoundEdits.Peak(_clip, from, to) * by > 1;
        Change(c => SoundEdits.Volume(c, from, to, by, by), crackles ? "Louder. The loudest moments are cut off now and may crackle." : by > 1 ? "Louder." : "Quieter.");
    }

    private void FullVolume()
    {
        var (from, to) = Part;
        double peak = SoundEdits.Peak(_clip, from, to);
        if (peak <= 0) { _says.Text = "This part is silent."; return; }
        if (peak >= 0.98) { _says.Text = "It is at full volume already."; return; }
        Change(c => SoundEdits.Volume(c, from, to, 0.99 / peak, 0.99 / peak), "As loud as it can be.");
    }

    private void Fade(bool into)
    {
        var (from, to) = Part;
        if (_wave.Selection is var (f, t) && t <= f) { if (into) to = Math.Max(1, to / 4); else from = to - Math.Max(1, to / 4); }
        Change(c => SoundEdits.Volume(c, from, to, into ? 0 : 1, into ? 1 : 0), into ? "Fades in." : "Fades out.");
    }

    private void Undo() => Step(_undo, _redo, "Taken back.");
    private void Redo() => Step(_redo, _undo, "Made again.");
    private void Step(List<AudioClipData> from, List<AudioClipData> to, string says)
    {
        if (from.Count == 0) return;
        _output.Stop();
        to.Add(_clip);
        _clip = from[^1];
        from.RemoveAt(from.Count - 1);
        _says.Text = says;
        ShowClip();
    }

    private void ShowClip()
    {
        _wave.Show(_clip);
        UpdateState();
    }

    private void UpdateState()
    {
        Title = $"{_asset.FileName}{(IsDirty ? " *" : "")}";
        _about.Text = $"{SoundStrip.Describe(_clip)}  ·  loudest moment {SoundEdits.Peak(_clip, 0, _clip.Frames()) * 100:0} %";
        var (from, to) = _wave.Selection;
        _keep.IsEnabled = _remove.IsEnabled = to > from;
        if (!_from.IsFocused) _from.Text = Seconds(from);
        if (!_to.IsFocused) _to.Text = Seconds(to);
        _undoButton.IsEnabled = _undo.Count > 0;
        _redoButton.IsEnabled = _redo.Count > 0;
        _save.IsEnabled = IsDirty;
    }

    private string Seconds(int frame) => (frame / (double)_clip.SampleRate).ToString("0.###", CultureInfo.InvariantCulture);

    private void ReadFields()
    {
        var (from, to) = _wave.Selection;
        int Read(TextBox box, int now) => box.Text == Seconds(now) ? now
            : double.TryParse((box.Text ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && double.IsFinite(s) ? (int)Math.Round(Math.Clamp(s, 0, _clip.Length) * _clip.SampleRate) : now;
        _wave.Select(Read(_from, from), Read(_to, to));
        (_from.Text, _to.Text) = (Seconds(_wave.Selection.From), Seconds(_wave.Selection.To));
        UpdateState();
    }

    // ---------------------------------------------------------------------------------------------- playing

    private void PlayOrStop()
    {
        if (_timer.IsEnabled) { _output.Stop(); Tick(); return; }
        var (from, to) = Part;
        _playsFrom = from / (double)_clip.SampleRate;
        if (!_output.Play(from == 0 && to == _clip.Frames() ? _clip : SoundEdits.Keep(_clip, from, to), _repeat.IsChecked == true))
        {
            _says.Text = "No sound output was found on this computer.";
            return;
        }
        _play.Content = "Stop";
        _timer.Start();
    }

    private void Tick()
    {
        if (_output.IsPlaying) { _wave.SetHead(_playsFrom + _output.Position); return; }
        _timer.Stop();
        _wave.SetHead(null);
        _play.Content = "Play";
    }

    // ---------------------------------------------------------------------------------------------- saving

    /// <summary>Writes the sound. False when that didn't work; the window then says why.</summary>
    public async Task<bool> SaveAsync(bool copy)
    {
        var clip = _clip;
        var folder = Path.GetDirectoryName(_asset.FullPath)!;
        var path = _asset.FullPath;
        if (copy)
        {
            var name = AssetFiles.SplitName(_asset.FileName).Name;
            path = Path.Combine(folder, $"{name} edited.wav");
            for (int i = 2; File.Exists(path); i++) path = Path.Combine(folder, $"{name} edited {i}.wav");
        }
        else if (!IsDirty) return true;
        try { await Task.Run(() => SafeFile.WriteAllBytes(path, AudioDecoders.EncodeWav(clip), _project.BackupPath)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _says.Text = $"It could not be saved: {ex.Message}";
            return false;
        }
        Saved = ProjectPaths.ToRelative(_project.RootPath, path);
        _savedClip = clip;
        _says.Text = copy ? $"Saved as {Path.GetFileName(path)}. This window still shows {_asset.FileName}." : "Saved.";
        UpdateState();
        return true;
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closing || !IsDirty) { _output.Stop(); _timer.Stop(); return; }
        e.Cancel = true;
        var save = IsWav ? "Save" : "Save as a Copy";
        var answer = await Dialogs.Ask(this, "Save your changes?", $"You changed '{_asset.FileName}' and didn't save it.", save, "Don't Save", "Cancel");
        if (answer == save ? !await SaveAsync(copy: !IsWav) : answer != "Don't Save") return;
        _closing = true;
        Close();
    }
}
