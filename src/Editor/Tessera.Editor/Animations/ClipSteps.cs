using Tessera.Animation;

namespace Tessera.Editor.Animations;

/// <summary>One frame on the timeline: which cell of the picture it shows, for how many seconds, and its events.</summary>
public sealed record ClipStep(int Cell, float Seconds, IReadOnlyList<string> Events);

/// <summary>
/// Changes to the frames of a clip. Times and events belong to their frame, so they move, copy and go away with it.
/// None of these can leave a clip without frames, because such a clip can't be saved.
/// </summary>
public static class ClipSteps
{
    public const float MinSeconds = 0.001f;

    public static float Normal(AnimationClip clip) => 1f / clip.Fps;

    public static List<ClipStep> Read(AnimationClip clip) =>
        clip.Frames.Select((cell, i) => new ClipStep(cell, (float)clip.GetStepDuration(i), clip.Events.Where(e => e.Frame == i).Select(e => e.Name).ToList())).ToList();

    public static void Write(AnimationClip clip, IReadOnlyList<ClipStep> steps)
    {
        if (steps.Count is 0 or > AnimationClip.MaxFrames) return;
        clip.Frames = steps.Select(s => s.Cell).ToArray();
        var normal = Normal(clip);
        // Times are only written when they differ from the speed of the clip.
        clip.Durations = steps.All(s => Math.Abs(s.Seconds - normal) < 0.00005f) ? null
            : steps.Select(s => Math.Clamp(MathF.Round(s.Seconds, 4), MinSeconds, AnimationClip.MaxFrameDuration)).ToArray();
        clip.Events = steps.SelectMany((s, i) => s.Events.Select(e => new AnimationEvent(i, e))).ToList();
    }

    private static void Change(AnimationClip clip, Action<List<ClipStep>> edit)
    {
        var steps = Read(clip);
        edit(steps);
        Write(clip, steps);
    }

    /// <summary>Puts cells of the picture into the clip, before the frame <paramref name="at"/>.</summary>
    public static void Insert(AnimationClip clip, int at, IEnumerable<int> cells) =>
        Change(clip, s => s.InsertRange(Math.Clamp(at, 0, s.Count), cells.Select(c => new ClipStep(c, Normal(clip), []))));

    /// <summary>Copies frames and puts the copies after the last of them. Events are not copied: they would be heard twice.</summary>
    public static void Duplicate(AnimationClip clip, IReadOnlyCollection<int> which) => Change(clip, s =>
    {
        if (which.Count == 0) return;
        s.InsertRange(which.Max() + 1, which.Order().Select(i => s[i] with { Events = [] }).ToList());
    });

    /// <summary>Takes frames out. Returns false when nothing would be left.</summary>
    public static bool Remove(AnimationClip clip, IReadOnlyCollection<int> which)
    {
        if (which.Count == 0 || clip.Frames.Where((_, i) => !which.Contains(i)).Any() == false) return false;
        Change(clip, s => { foreach (var i in which.OrderDescending()) s.RemoveAt(i); });
        return true;
    }

    /// <summary>Moves frames, which stay in their order, to before the frame <paramref name="to"/>. Returns where the first one is now.</summary>
    public static int Move(AnimationClip clip, IReadOnlyCollection<int> which, int to)
    {
        int first = to - which.Count(i => i < to);
        Change(clip, s =>
        {
            var moved = which.Order().Select(i => s[i]).ToList();
            foreach (var i in which.OrderDescending()) s.RemoveAt(i);
            first = Math.Clamp(first, 0, s.Count);
            s.InsertRange(first, moved);
        });
        return first;
    }

    /// <summary>Turns the order of these frames around.</summary>
    public static void Reverse(AnimationClip clip, IReadOnlyCollection<int> which) => Change(clip, s =>
    {
        var at = which.Order().ToList();
        var turned = at.Select(i => s[i]).Reverse().ToList();
        for (int i = 0; i < at.Count; i++) s[at[i]] = turned[i];
    });

    public static void SetSeconds(AnimationClip clip, IReadOnlyCollection<int> which, float seconds) =>
        Change(clip, s => { foreach (var i in which) s[i] = s[i] with { Seconds = Math.Clamp(seconds, MinSeconds, AnimationClip.MaxFrameDuration) }; });

    /// <summary>Gives every frame the same time again.</summary>
    public static void EvenTimes(AnimationClip clip) => clip.Durations = null;

    /// <summary>Changes the speed. Frames that are shown longer or shorter than the others stay so.</summary>
    public static void SetFps(AnimationClip clip, float fps)
    {
        fps = Math.Clamp(fps, 0.1f, AnimationClip.MaxFps);
        var factor = clip.Fps / fps;
        var times = clip.Durations?.Select(d => Math.Clamp(d * factor, MinSeconds, AnimationClip.MaxFrameDuration)).ToArray();
        clip.Fps = fps;
        clip.Durations = times;
    }

    /// <summary>Sets the events of a frame from text with commas between the names.</summary>
    public static void SetEvents(AnimationClip clip, IReadOnlyCollection<int> which, string names)
    {
        var list = names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(n => n.Length > AnimationClip.MaxEventName ? n[..AnimationClip.MaxEventName].Trim() : n).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Change(clip, s => { foreach (var i in which) s[i] = s[i] with { Events = list }; });
    }
}
