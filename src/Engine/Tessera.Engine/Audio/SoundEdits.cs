namespace Tessera.Audio;

/// <summary>
/// Changes to a sound. Each one returns a new sound and leaves the old one as it is. Positions are frames: one sample of every channel.
/// </summary>
public static class SoundEdits
{
    public static int Frames(this AudioClipData clip) => clip.Samples.Length / clip.Channels;

    private static (int From, int To) Range(AudioClipData clip, int from, int to)
    {
        int n = clip.Frames();
        from = Math.Clamp(from, 0, n);
        return (from, Math.Clamp(to, from, n));
    }

    /// <summary>Only the part between two positions.</summary>
    public static AudioClipData Keep(AudioClipData clip, int from, int to)
    {
        (from, to) = Range(clip, from, to);
        return new(clip.Channels, clip.SampleRate, clip.Samples[(from * clip.Channels)..(to * clip.Channels)]);
    }

    /// <summary>Everything but the part between two positions.</summary>
    public static AudioClipData Remove(AudioClipData clip, int from, int to)
    {
        (from, to) = Range(clip, from, to);
        return new(clip.Channels, clip.SampleRate, [.. clip.Samples.AsSpan(0, from * clip.Channels), .. clip.Samples.AsSpan(to * clip.Channels)]);
    }

    /// <summary>Changes the volume from one factor to another over a part: the same factor twice makes it louder or quieter, 0 to 1 fades it in.</summary>
    public static AudioClipData Volume(AudioClipData clip, int from, int to, double first, double last)
    {
        (from, to) = Range(clip, from, to);
        var s = (short[])clip.Samples.Clone();
        double step = to - from > 1 ? (last - first) / (to - from - 1) : 0;
        for (int f = from; f < to; f++)
        {
            double k = first + step * (f - from);
            for (int i = f * clip.Channels; i < (f + 1) * clip.Channels; i++) s[i] = (short)Math.Clamp(Math.Round(s[i] * k), short.MinValue, short.MaxValue);
        }
        return new(clip.Channels, clip.SampleRate, s);
    }

    /// <summary>The loudest moment of a part, 0..1.</summary>
    public static double Peak(AudioClipData clip, int from, int to)
    {
        (from, to) = Range(clip, from, to);
        int max = 0;
        foreach (var v in clip.Samples.AsSpan(from * clip.Channels, (to - from) * clip.Channels)) max = Math.Max(max, Math.Abs((int)v));
        return max / 32768.0;
    }

    /// <summary>Plays a part backwards.</summary>
    public static AudioClipData Reverse(AudioClipData clip, int from, int to)
    {
        (from, to) = Range(clip, from, to);
        var s = (short[])clip.Samples.Clone();
        for (int f = from; f < to; f++)
            Array.Copy(clip.Samples, f * clip.Channels, s, (to - 1 - (f - from)) * clip.Channels, clip.Channels);
        return new(clip.Channels, clip.SampleRate, s);
    }

    /// <summary>The lowest and highest value (-1..1) in each of a number of equal parts, for drawing the sound.</summary>
    public static (float Low, float High)[] Outline(AudioClipData clip, int parts)
    {
        var result = new (float, float)[Math.Max(0, parts)];
        long n = clip.Frames();
        for (int p = 0; p < result.Length && n > 0; p++)
        {
            int from = (int)(n * p / parts), to = Math.Max(from + 1, (int)(n * (p + 1) / parts));
            short low = short.MaxValue, high = short.MinValue;
            foreach (var v in clip.Samples.AsSpan(from * clip.Channels, (to - from) * clip.Channels))
            {
                if (v < low) low = v;
                if (v > high) high = v;
            }
            result[p] = (low / 32768f, high / 32768f);
        }
        return result;
    }
}
