using System.Text.Json.Nodes;
using Tessera.Core;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.Animation;

/// <summary>A named moment of a clip, such as "step": raised when playback reaches position <paramref name="Frame"/> of <see cref="AnimationClip.Frames"/>.</summary>
public sealed record AnimationEvent(int Frame, string Name);

/// <summary>
/// A sprite animation clip: an ordered list of sprite-sheet frame indices of one texture, played at a fixed rate
/// (<see cref="Fps"/>) or with per-frame <see cref="Durations"/>. Stored as <c>Animations/&lt;Name&gt;.anim.json</c>:
/// <code>
/// { "formatVersion": 1, "id": "player-run", "name": "Player Run", "texture": "tex-player",
///   "frames": [8, 9, 10, 11], "fps": 12, "loop": true }
/// </code>
/// Frame indices number the cells of the texture's sprite sheet row-major from the top-left (see the texture's
/// <c>.meta</c> "slice" settings and <see cref="Rendering2D.SpriteSheet"/>).
/// </summary>
public sealed class AnimationClip
{
    /// <summary>Current on-disk format version of clip files.</summary>
    public const int FormatVersion = 1;
    /// <summary>File suffix of clip documents.</summary>
    public const string FileExtension = ".anim.json";
    /// <summary>Largest allowed <see cref="Fps"/>.</summary>
    public const float MaxFps = 240f;
    /// <summary>Largest allowed per-frame duration in seconds.</summary>
    public const float MaxFrameDuration = 60f;
    /// <summary>Largest number of frames in one clip.</summary>
    public const int MaxFrames = 4096;
    /// <summary>Largest number of events in one clip.</summary>
    public const int MaxEvents = 4096;
    /// <summary>Longest name of an event.</summary>
    public const int MaxEventName = 64;

    private static readonly string[] Keys = ["formatVersion", "id", "name", "texture", "frames", "fps", "loop", "durations", "events"];
    private static readonly string[] EventKeys = ["frame", "name"];

    private int[] _frames = [];
    private float[]? _durations;
    private float _fps = 12f;
    private double[]? _ends; // cumulative end time of each step (lazy)

    /// <summary>Stable clip id (referenced by SpriteAnimator.clip and <see cref="IAnimationPlayer.Play"/>).</summary>
    public string Id { get; set; } = Ids.New();

    /// <summary>Display name.</summary>
    public string Name { get; set; } = "Animation";

    /// <summary>Asset id of the sliced texture (sprite sheet) the frames index into.</summary>
    public string? Texture { get; set; }

    /// <summary>Sprite-sheet frame indices in playback order (may repeat).</summary>
    public int[] Frames
    {
        get => _frames;
        set { _frames = value ?? []; _ends = null; }
    }

    /// <summary>Frames per second when <see cref="Durations"/> is null. Valid range (0, 240].</summary>
    public float Fps
    {
        get => _fps;
        set { _fps = value; _ends = null; }
    }

    /// <summary>Whether playback wraps around to the first frame. Non-looping clips hold the last frame.</summary>
    public bool Loop { get; set; } = true;

    /// <summary>Optional per-frame durations in seconds (one per entry of <see cref="Frames"/>), overriding <see cref="Fps"/>.</summary>
    public float[]? Durations
    {
        get => _durations;
        set { _durations = value; _ends = null; }
    }

    /// <summary>Named moments of the clip, in no particular order. They are raised when playback reaches their frame.</summary>
    public List<AnimationEvent> Events { get; set; } = [];

    /// <summary>Notes from the file (keys that start with "_", and "$schema"), kept so that saving does not lose them.</summary>
    private List<KeyValuePair<string, JsonNode?>> _notes = [];

    /// <summary>Project-relative path of the file the clip was loaded from (null for clips built in code). Not serialized.</summary>
    public string? RelativePath { get; set; }

    /// <summary>Whether <paramref name="idOrName"/> means this clip (see <see cref="AnimationLibrary.Find"/>).</summary>
    public bool Matches(string? idOrName) => Id == idOrName || string.Equals(Name, idOrName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Number of frames (steps) in the clip.</summary>
    public int FrameCount => _frames.Length;

    /// <summary>Total length of one playthrough in seconds (0 for an empty or invalid clip).</summary>
    public double Duration
    {
        get
        {
            var ends = Ends();
            return ends.Length == 0 ? 0 : ends[^1];
        }
    }

    /// <summary>Duration in seconds of step <paramref name="step"/> (index into <see cref="Frames"/>); 0 when out of range.</summary>
    public double GetStepDuration(int step)
    {
        if ((uint)step >= (uint)_frames.Length) return 0;
        if (_durations is not null && _durations.Length == _frames.Length) return SafeDuration(_durations[step]);
        return SafeFps(_fps) is var f && f > 0 ? 1.0 / f : 0;
    }

    /// <summary>
    /// Step (index into <see cref="Frames"/>) shown at <paramref name="time"/> seconds into a playthrough. Times
    /// past the end return the last step; negative times return 0. Looping is handled by the caller (wrap first).
    /// </summary>
    public int GetStepAt(double time)
    {
        var ends = Ends();
        if (ends.Length == 0) return 0;
        if (!(time > 0)) return 0;
        // Small tolerance so accumulated float deltas that land exactly on a boundary advance the frame.
        time += 1e-7;
        if (time >= ends[^1]) return ends.Length - 1;
        int lo = 0, hi = ends.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (time < ends[mid]) hi = mid; else lo = mid + 1;
        }
        return lo;
    }

    private double[] Ends()
    {
        var ends = _ends;
        if (ends is not null && ends.Length == _frames.Length) return ends;
        ends = new double[_frames.Length];
        double t = 0;
        for (int i = 0; i < ends.Length; i++)
        {
            t += GetStepDuration(i);
            ends[i] = t;
        }
        _ends = ends;
        return ends;
    }

    private static float SafeFps(float f) => float.IsFinite(f) && f > 0 ? Math.Min(f, MaxFps) : 0;
    private static double SafeDuration(float d) => float.IsFinite(d) && d > 0 ? Math.Min(d, MaxFrameDuration) : 0;

    /// <summary>Serializes the clip with stable key order (deterministic output, LF line endings, trailing newline).</summary>
    public string Serialize()
    {
        var json = new JsonObject
        {
            ["formatVersion"] = FormatVersion,
            ["id"] = Id,
            ["name"] = Name,
            ["texture"] = Texture,
            ["frames"] = new JsonArray(_frames.Select(f => (JsonNode)f).ToArray()),
            ["fps"] = Json.R(_fps),
            ["loop"] = Loop,
        };
        if (_durations is not null)
            json["durations"] = new JsonArray(_durations.Select(d => (JsonNode)Json.R(d)).ToArray());
        if (Events.Count > 0)
            json["events"] = new JsonArray(Events.OrderBy(e => e.Frame).Select(e => (JsonNode)new JsonObject { ["frame"] = e.Frame, ["name"] = e.Name }).ToArray());
        foreach (var (key, value) in _notes) json[key] = value?.DeepClone();
        return Json.Format(json);
    }

    /// <summary>A copy with another id.</summary>
    public AnimationClip Clone(string id) => new()
    {
        Id = id, Name = Name, Texture = Texture, Frames = [.. _frames], Fps = _fps, Loop = Loop, Durations = _durations is null ? null : [.. _durations],
        Events = [.. Events], _notes = _notes.Select(n => KeyValuePair.Create(n.Key, n.Value?.DeepClone())).ToList(),
    };

    /// <summary>
    /// Parses a clip document. Never throws: every problem is added to <paramref name="issues"/> (with JSON path and a
    /// fix hint) and null is returned when the document has any error.
    /// </summary>
    public static AnimationClip? Deserialize(string text, IssueList issues)
    {
        int errorsBefore = CountErrors(issues);
        try
        {
            return Read(text, issues, errorsBefore);
        }
        catch (Exception ex) // defensive: malformed input must never crash a loader
        {
            issues.Error(IssueCodes.InvalidJson, $"Could not read animation clip: {ex.Message}", hint: "Check the file against docs/schemas/animation.schema.json.");
            return null;
        }
    }

    private static AnimationClip? Read(string text, IssueList issues, int errorsBefore)
    {
        var root = Json.ParseObject(text ?? "", issues);
        if (root is null) return null;

        if (!root.TryGetPropertyValue("formatVersion", out var vNode) || vNode is null)
            issues.Warning(IssueCodes.MissingFormatVersion, $"No \"formatVersion\"; assuming {FormatVersion}.", "formatVersion", $"Add \"formatVersion\": {FormatVersion}.");
        else if (!Json.TryNumber(vNode, out var v) || v != Math.Floor(v) || v < 1)
            issues.Error(AnimationIssueCodes.UnsupportedClipFormat, $"\"formatVersion\" must be a positive whole number, but got {Json.Describe(vNode)}.", "formatVersion",
                $"Set \"formatVersion\": {FormatVersion}.");
        else if (v > FormatVersion)
        {
            issues.Error(AnimationIssueCodes.UnsupportedClipFormat, $"This animation clip was made with a newer version of {EngineInfo.ProductName}. It uses format version {v}; this version ({EngineInfo.Version}) reads up to {FormatVersion}.",
                "formatVersion", "Update the engine, or set formatVersion to 1 if the file was written by hand.");
            return null;
        }

        Json.CheckUnknownKeys(root, Keys, "", issues, "animation clip");

        var clip = new AnimationClip();
        var id = Json.ReadId(root, "id", "", issues, required: true);
        if (id is not null) clip.Id = id;
        clip.Name = Json.ReadString(root, "name", "", issues, required: false) ?? id ?? "Animation";

        if (!root.TryGetPropertyValue("texture", out var texNode) || texNode is null)
            issues.Error(IssueCodes.MissingField, "Missing required field \"texture\".", "texture",
                "Add \"texture\": \"<asset id>\" with the id from the sprite sheet's .meta file (the texture needs a \"slice\" setting).");
        else
            clip.Texture = Json.ReadId(root, "texture", "", issues, required: true);

        ReadFrames(root, clip, issues);

        if (root.TryGetPropertyValue("fps", out var fpsNode) && fpsNode is not null)
        {
            if (Json.TryNumber(fpsNode, out var fps) && fps > 0 && fps <= MaxFps) clip.Fps = (float)fps;
            else issues.Error(AnimationIssueCodes.InvalidFps, $"\"fps\" must be a number greater than 0 and at most {MaxFps}, but got {Json.Describe(fpsNode)}.", "fps",
                "Use a frame rate such as 8, 12 or 24.");
        }

        clip.Loop = Json.ReadBool(root, "loop", "", issues, true);
        ReadDurations(root, clip, issues);
        ReadEvents(root, clip, issues);
        foreach (var (key, value) in root) if (key.StartsWith('_') || key == "$schema") clip._notes.Add(new(key, value?.DeepClone()));

        return CountErrors(issues) > errorsBefore ? null : clip;
    }

    private static void ReadFrames(JsonObject root, AnimationClip clip, IssueList issues)
    {
        if (!root.TryGetPropertyValue("frames", out var node) || node is null)
        {
            issues.Error(AnimationIssueCodes.EmptyFrames, "Missing required field \"frames\".", "frames",
                "Add \"frames\": [0, 1, 2, 3] with the sprite-sheet cell indices to show (row-major from the top-left, starting at 0).");
            return;
        }
        if (node is not JsonArray arr)
        {
            issues.Error(IssueCodes.WrongType, $"\"frames\" must be an array of whole numbers, but got {Json.Describe(node)}.", "frames", "Use e.g. \"frames\": [0, 1, 2, 3].");
            return;
        }
        if (arr.Count == 0)
        {
            issues.Error(AnimationIssueCodes.EmptyFrames, "\"frames\" is empty; a clip needs at least one frame.", "frames", "Add sprite-sheet cell indices, e.g. [0, 1, 2, 3].");
            return;
        }
        if (arr.Count > MaxFrames)
        {
            issues.Error(AnimationIssueCodes.TooManyFrames, $"\"frames\" has {arr.Count} entries; the limit is {MaxFrames}.", "frames", "Split the animation into several clips.");
            return;
        }
        var frames = new int[arr.Count];
        for (int i = 0; i < arr.Count; i++)
        {
            if (Json.TryNumber(arr[i], out var d) && d == Math.Floor(d) && d >= 0 && d <= int.MaxValue) frames[i] = (int)d;
            else issues.Error(AnimationIssueCodes.InvalidFrameIndex, $"Frame {i} must be a whole number >= 0, but got {Json.Describe(arr[i])}.", $"frames[{i}]",
                "Use a sprite-sheet cell index (0 = top-left cell).");
        }
        clip.Frames = frames;
    }

    private static void ReadDurations(JsonObject root, AnimationClip clip, IssueList issues)
    {
        if (!root.TryGetPropertyValue("durations", out var node) || node is null) return;
        if (node is not JsonArray arr)
        {
            issues.Error(IssueCodes.WrongType, $"\"durations\" must be an array of seconds, but got {Json.Describe(node)}.", "durations",
                "Use e.g. \"durations\": [0.1, 0.1, 0.25], one entry per frame, or remove it to use \"fps\".");
            return;
        }
        if (arr.Count != clip.Frames.Length)
        {
            issues.Error(AnimationIssueCodes.DurationsLengthMismatch, $"\"durations\" has {arr.Count} entries but \"frames\" has {clip.Frames.Length}.", "durations",
                "Give exactly one duration (in seconds) per frame, or remove \"durations\" to use \"fps\".");
            return;
        }
        var durations = new float[arr.Count];
        for (int i = 0; i < arr.Count; i++)
        {
            if (Json.TryNumber(arr[i], out var d) && d > 0 && d <= MaxFrameDuration) durations[i] = (float)d;
            else issues.Error(AnimationIssueCodes.InvalidDuration, $"Duration {i} must be a number of seconds greater than 0 and at most {MaxFrameDuration}, but got {Json.Describe(arr[i])}.",
                $"durations[{i}]", "Use e.g. 0.1 for a tenth of a second.");
        }
        clip.Durations = durations;
    }

    private static void ReadEvents(JsonObject root, AnimationClip clip, IssueList issues)
    {
        if (!root.TryGetPropertyValue("events", out var node) || node is null) return;
        const string hint = "Use e.g. \"events\": [{ \"frame\": 2, \"name\": \"step\" }]. \"frame\" is a position in \"frames\", starting at 0.";
        if (node is not JsonArray arr)
        {
            issues.Error(IssueCodes.WrongType, $"\"events\" must be an array, but got {Json.Describe(node)}.", "events", hint);
            return;
        }
        if (arr.Count > MaxEvents)
        {
            issues.Error(AnimationIssueCodes.InvalidEvent, $"\"events\" has {arr.Count} entries; the limit is {MaxEvents}.", "events", "Remove some events.");
            return;
        }
        for (int i = 0; i < arr.Count; i++)
        {
            var path = $"events[{i}]";
            if (arr[i] is not JsonObject item) { issues.Error(IssueCodes.WrongType, $"Event {i} must be an object, but got {Json.Describe(arr[i])}.", path, hint); continue; }
            Json.CheckUnknownKeys(item, EventKeys, path, issues, "animation event");
            item.TryGetPropertyValue("frame", out var frameNode);
            var name = Json.ReadString(item, "name", path, issues, required: true)?.Trim();
            bool ok = Json.TryNumber(frameNode, out var frame) && frame == Math.Floor(frame) && frame >= 0 && frame < clip.Frames.Length;
            if (!ok) issues.Error(AnimationIssueCodes.InvalidEvent, $"The frame of event {i} must be a position in \"frames\" (0 to {Math.Max(0, clip.Frames.Length - 1)}), but got {Json.Describe(frameNode)}.", path + ".frame", hint);
            if (name is { Length: 0 or > MaxEventName }) { issues.Error(AnimationIssueCodes.InvalidEvent, $"The name of event {i} must have 1 to {MaxEventName} characters.", path + ".name", hint); ok = false; }
            if (ok && name is not null) clip.Events.Add(new AnimationEvent((int)frame, name));
        }
    }

    private static int CountErrors(IssueList issues)
    {
        int n = 0;
        var items = issues.Items;
        for (int i = 0; i < items.Count; i++) if (items[i].Severity == IssueSeverity.Error) n++;
        return n;
    }

    /// <inheritdoc />
    public override string ToString() => $"{Name} ({Id}, {FrameCount} frames)";
}
