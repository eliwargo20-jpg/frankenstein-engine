using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Tessera.Audio;

namespace Tessera.Editor.Sounds;

/// <summary>A sound with a button to hear it, for the details of an asset.</summary>
public sealed class SoundStrip : StackPanel
{
    private readonly ISoundOutput _output;
    private readonly WaveCanvas _wave = new() { Height = 56 };
    private readonly Button _play = new() { Content = "Play", FontSize = 12, Padding = new Thickness(12, 3), MinWidth = 64, HorizontalContentAlignment = HorizontalAlignment.Center, IsEnabled = false };
    private readonly TextBlock _about = new() { Text = "Reading…", Classes = { "muted" }, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private AudioClipData? _clip;

    public SoundStrip(ISoundOutput output)
    {
        _output = output;
        Spacing = 6;
        Children.Add(new Border { BorderBrush = Tokens.Border, BorderThickness = new Thickness(1), Child = _wave });
        Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _play, _about } });
        ToolTip.SetTip(_play, "Plays the sound.");
        _play.Click += (_, _) => PlayOrStop();
        _timer.Tick += (_, _) => Tick();
    }

    public void Show(AudioClipData? clip, string? problem)
    {
        _clip = clip;
        _wave.Show(clip);
        _play.IsEnabled = clip is not null;
        _about.Text = clip is null ? problem : Describe(clip);
    }

    /// <summary>"1.25 s · stereo · 44100 Hz"</summary>
    public static string Describe(AudioClipData clip) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{clip.Length:0.00} s  ·  {(clip.Channels == 1 ? "mono" : "stereo")}  ·  {clip.SampleRate} Hz");

    private void PlayOrStop()
    {
        if (_timer.IsEnabled) { _output.Stop(); Tick(); return; }
        if (_clip is null) return;
        if (!_output.Play(_clip, false)) { _about.Text = "No sound output was found on this computer."; return; }
        _play.Content = "Stop";
        _timer.Start();
    }

    private void Tick()
    {
        if (_output.IsPlaying) { _wave.SetHead(_output.Position); return; }
        _timer.Stop();
        _wave.SetHead(null);
        _play.Content = "Play";
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_timer.IsEnabled) { _output.Stop(); Tick(); }
    }
}
