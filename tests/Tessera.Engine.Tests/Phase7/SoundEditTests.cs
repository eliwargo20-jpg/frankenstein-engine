using Tessera.Audio;

namespace Tessera.Engine.Tests.Phase7;

/// <summary>Cutting, volume and fades, on mono and stereo sounds.</summary>
public sealed class SoundEditTests
{
    private static AudioClipData Mono(params short[] s) => new(1, 1000, s);
    private static AudioClipData Stereo(params short[] s) => new(2, 1000, s);

    [Fact]
    public void KeepAndRemove_CutWholeFrames()
    {
        var c = Stereo(1, -1, 2, -2, 3, -3, 4, -4);
        Assert.Equal([2, -2, 3, -3], SoundEdits.Keep(c, 1, 3).Samples);
        Assert.Equal([1, -1, 4, -4], SoundEdits.Remove(c, 1, 3).Samples);
        Assert.Equal(c.Samples, SoundEdits.Keep(c, -5, 99).Samples);
        Assert.Empty(SoundEdits.Keep(c, 3, 1).Samples);
        Assert.Equal([1, -1, 2, -2, 3, -3, 4, -4], c.Samples);
    }

    [Fact]
    public void Volume_ScalesFadesAndStopsAtTheLimit()
    {
        Assert.Equal([100, 200, -200, 100], SoundEdits.Volume(Mono(100, 100, -100, 100), 1, 3, 2, 2).Samples);
        Assert.Equal([0, 500, 1000], SoundEdits.Volume(Mono(1000, 1000, 1000), 0, 3, 0, 1).Samples);
        Assert.Equal([1000, 1000, 500, 500, 0, 0], SoundEdits.Volume(Stereo(1000, 1000, 1000, 1000, 1000, 1000), 0, 3, 1, 0).Samples);
        Assert.Equal([short.MaxValue, short.MinValue], SoundEdits.Volume(Mono(30000, -30000), 0, 2, 3, 3).Samples);
    }

    [Fact]
    public void PeakReverseAndOutline()
    {
        var c = Stereo(1, 2, 3, 4, 5, -16384);
        Assert.Equal(0.5, SoundEdits.Peak(c, 0, 3));
        Assert.Equal(1.0, SoundEdits.Peak(Mono(short.MinValue), 0, 1));
        Assert.Equal([3, 4, 1, 2, 5, -16384], SoundEdits.Reverse(c, 0, 2).Samples);
        var o = SoundEdits.Outline(Mono(0, 16384, -16384, 0), 2);
        Assert.Equal([(0f, 0.5f), (-0.5f, 0f)], o);
        Assert.Equal(10, SoundEdits.Outline(Mono(1, 2), 10).Length); // more columns than samples
    }

    [Fact]
    public void ASoundStaysTheSame_WhenItIsSavedAndReadAgain()
    {
        var c = Stereo(1, -1, short.MaxValue, short.MinValue + 1, 12345, -12345);
        var back = AudioDecoders.Wav(new MemoryStream(AudioDecoders.EncodeWav(c)));
        Assert.Equal((2, 1000), (back.Channels, back.SampleRate));
        Assert.Equal(c.Samples, back.Samples);
    }
}
