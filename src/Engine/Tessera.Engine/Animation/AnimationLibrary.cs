using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Projects;
using Tessera.Rendering2D;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Animation;

/// <summary>
/// All animation clips of a project, indexed by id. Built by scanning <c>&lt;project&gt;/Animations/**/*.anim.json</c>
/// (<see cref="Load"/>) or from clips made in code (<see cref="Add"/>). At play time the runtime registers one library
/// as a service (<c>GameServices.Register(library)</c>) and every <see cref="SpriteAnimator"/> resolves clips through it.
/// </summary>
/// <remarks>
/// Clip files are untrusted input: files larger than <see cref="MaxClipFileBytes"/> are refused, at most
/// <see cref="MaxClipFiles"/> files are read, symbolic links/junctions are not followed and every path must resolve
/// inside the project. Loading never throws; problems are reported to the given <see cref="IssueList"/>.
/// </remarks>
public sealed class AnimationLibrary
{
    /// <summary>Project folder that holds clip documents.</summary>
    public const string AnimationsFolder = "Animations";
    /// <summary>Largest clip file that will be read (1 MiB).</summary>
    public const long MaxClipFileBytes = 1024 * 1024;
    /// <summary>Largest number of clip files read from one project.</summary>
    public const int MaxClipFiles = 4096;

    private readonly Dictionary<string, AnimationClip> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AnimationClip> _byName = new(StringComparer.OrdinalIgnoreCase); // the first clip with a name
    private readonly List<AnimationClip> _all = [];

    /// <summary>
    /// Document indexer for <see cref="AssetDatabase.RegisterDocumentIndexer"/>. Makes every clip file appear in the
    /// asset database as an <see cref="AssetType.AnimationClip"/> entry so <c>AssetRef</c> properties with
    /// <c>AssetType = AnimationClip</c> (e.g. <c>SpriteAnimator.clip</c>) validate through the normal asset-reference
    /// checks. File-level problems (invalid JSON, unknown fields, bad values, oversized files, misnamed files) are
    /// reported here; duplicate ids are reported by the asset database (TS1305).
    /// </summary>
    public static readonly AssetDatabase.DocumentIndexer Indexer = IndexDocuments;

    /// <summary>Creates an empty library.</summary>
    public AnimationLibrary() { }

    /// <summary>Creates a library from clips built in code. Clips with duplicate ids after the first are ignored.</summary>
    public AnimationLibrary(IEnumerable<AnimationClip> clips)
    {
        foreach (var c in clips) Add(c);
    }

    /// <summary>Absolute project root the library was loaded from (null for libraries built in code).</summary>
    public string? ProjectRoot { get; private set; }

    /// <summary>All clips in load order (sorted by file path when loaded from disk).</summary>
    public IReadOnlyList<AnimationClip> All => _all;

    /// <summary>Number of clips.</summary>
    public int Count => _all.Count;

    /// <summary>Clip with the given id, or null.</summary>
    public AnimationClip? Get(string? id) => string.IsNullOrEmpty(id) ? null : _byId.GetValueOrDefault(id);

    /// <summary>Clip with the given id or, when there is none, with that name (upper and lower case are the same). Null when neither exists.</summary>
    public AnimationClip? Find(string? idOrName) =>
        Get(idOrName) ?? (string.IsNullOrEmpty(idOrName) ? null : _byName.GetValueOrDefault(idOrName));

    /// <summary>Adds a clip. Returns false (and adds nothing) when the clip is null or another clip already has its id.</summary>
    public bool Add(AnimationClip clip)
    {
        if (clip is null || string.IsNullOrEmpty(clip.Id) || _byId.ContainsKey(clip.Id)) return false;
        _byId[clip.Id] = clip;
        _byName.TryAdd(clip.Name, clip);
        _all.Add(clip);
        return true;
    }

    /// <summary>
    /// Scans <c>&lt;projectRoot&gt;/Animations/</c> for clip files and loads every valid one. Parse problems, misnamed or
    /// oversized files and duplicate ids (<see cref="AnimationIssueCodes.DuplicateClipId"/>; the first file in path order
    /// wins) go to <paramref name="issues"/>. Never throws.
    /// </summary>
    public static AnimationLibrary Load(string projectRoot, IssueList issues)
    {
        var lib = new AnimationLibrary();
        try { lib.ProjectRoot = Path.GetFullPath(projectRoot); }
        catch (Exception) { return lib; }
        var savedFile = issues.CurrentFile;
        foreach (var clip in ScanClips(lib.ProjectRoot, issues))
        {
            if (lib.Add(clip)) continue;
            var existing = lib.Get(clip.Id)!;
            issues.CurrentFile = clip.RelativePath;
            issues.Error(AnimationIssueCodes.DuplicateClipId, $"Animation clip id '{clip.Id}' is also used by '{existing.RelativePath}'; this clip is ignored.", "id",
                $"Give this clip a unique \"id\" (e.g. \"{SuggestId(clip, lib)}\") and update SpriteAnimator.clip / Play() calls that should use it.");
        }
        issues.CurrentFile = savedFile;
        return lib;
    }

    private static string SuggestId(AnimationClip clip, AnimationLibrary lib)
    {
        for (int i = 2; i < 1000; i++)
        {
            var candidate = $"{clip.Id}-{i}";
            if (candidate.Length <= 64 && lib.Get(candidate) is null) return candidate;
        }
        return Ids.New();
    }

    private static IEnumerable<AssetEntry> IndexDocuments(string projectRoot, IssueList issues)
    {
        var entries = new List<AssetEntry>();
        string root;
        try { root = Path.GetFullPath(projectRoot); }
        catch (Exception) { return entries; }
        var savedFile = issues.CurrentFile;
        foreach (var clip in ScanClips(root, issues))
        {
            var rel = clip.RelativePath!;
            var full = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
            entries.Add(new AssetEntry(clip.Id, AssetType.AnimationClip, rel, full, new AssetMeta { Id = clip.Id, Type = AssetType.AnimationClip }));
        }
        issues.CurrentFile = savedFile;
        return entries;
    }

    /// <summary>Reads every clip file in path order, reporting file-level problems. Duplicate ids are left to the caller.</summary>
    private static List<AnimationClip> ScanClips(string root, IssueList issues)
    {
        var clips = new List<AnimationClip>();
        var dir = ProjectPaths.ResolveInside(root, AnimationsFolder);
        if (dir is null || !Directory.Exists(dir)) return clips;
        try
        {
            if ((new DirectoryInfo(dir).Attributes & FileAttributes.ReparsePoint) != 0)
            {
                issues.CurrentFile = AnimationsFolder;
                issues.Error(IssueCodes.PathOutsideProject, $"The {AnimationsFolder}/ folder is a symbolic link or junction, so its clips are ignored.", null,
                    $"Replace the link with a real {AnimationsFolder}/ folder inside the project and copy the .anim.json files into it.");
                return clips;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return clips; }

        List<string> files;
        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                MatchCasing = MatchCasing.CaseInsensitive,
                // Never follow symbolic links / junctions: they could point outside the project.
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System,
                MaxRecursionDepth = 32,
            };
            files = Directory.EnumerateFiles(dir, "*.json", options)
                .Where(f => !Path.GetFileName(f).StartsWith('.') && !f.Contains(".tmp-", StringComparison.Ordinal))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            issues.CurrentFile = AnimationsFolder;
            issues.Error(IssueCodes.FileUnreadable, $"Could not list the Animations folder: {ex.Message}", hint: "Check the folder's permissions.");
            return clips;
        }

        int read = 0;
        foreach (var file in files)
        {
            var rel = ProjectPaths.ToRelative(root, file);
            issues.CurrentFile = rel;
            if (ProjectPaths.ResolveInside(root, rel) is null)
            {
                issues.Error(IssueCodes.PathOutsideProject, "Clip file resolves outside the project and is ignored.", hint: "Keep animation clips inside the project's Animations/ folder.");
                continue;
            }
            if (!file.EndsWith(AnimationClip.FileExtension, StringComparison.OrdinalIgnoreCase))
            {
                issues.Warning(AnimationIssueCodes.ClipFileNaming, $"JSON file in {AnimationsFolder}/ is ignored because it does not end with '{AnimationClip.FileExtension}'.", null,
                    $"Rename it to <Name>{AnimationClip.FileExtension} if it is an animation clip.");
                continue;
            }
            if (read >= MaxClipFiles)
            {
                issues.Warning(AnimationIssueCodes.TooManyClipFiles, $"More than {MaxClipFiles} clip files in {AnimationsFolder}/; this file and the rest are ignored.", null,
                    "Merge or delete unused clips.");
                break;
            }
            read++;

            string text;
            try
            {
                var info = new FileInfo(file);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (info.Length > MaxClipFileBytes)
                {
                    issues.Error(AnimationIssueCodes.ClipFileTooLarge, $"Clip file is {info.Length} bytes, larger than the {MaxClipFileBytes} byte limit; it is ignored.", null,
                        "A clip only lists frame indices; split it into smaller clips or remove unrelated data.");
                    continue;
                }
                text = File.ReadAllText(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                issues.Error(AnimationIssueCodes.ClipFileTooLarge, $"Clip file could not be read: {ex.Message}", null, "Check that the file exists and is not locked by another program.");
                continue;
            }

            var clip = AnimationClip.Deserialize(text, issues);
            if (clip is null) continue;
            clip.RelativePath = rel;
            clips.Add(clip);
        }
        return clips;
    }

    // ---- Validation ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Validates the clips of an opened project against its assets (texture exists, is a Texture, is a sprite sheet, every
    /// frame index is inside the sheet, durations match frames) and checks SpriteAnimator setups in the given scenes.
    /// File-level problems of clip files are NOT repeated here when <paramref name="includeFileIssues"/> is false (the
    /// default), because <see cref="Indexer"/> already reported them when the project's asset database was refreshed.
    /// </summary>
    public static AnimationLibrary ValidateProject(GameProject project, IssueList issues, bool includeFileIssues = false) =>
        ValidateProject(project.RootPath, project.Assets, issues, includeFileIssues);

    /// <summary>
    /// Validates the clips under <paramref name="projectRoot"/> against <paramref name="assets"/>. Returns the loaded
    /// library. When <paramref name="includeFileIssues"/> is true, parse problems and duplicate ids are reported too.
    /// </summary>
    public static AnimationLibrary ValidateProject(string projectRoot, AssetDatabase assets, IssueList issues, bool includeFileIssues = false)
    {
        var lib = Load(projectRoot, includeFileIssues ? issues : new IssueList());
        lib.Validate(assets, issues);
        return lib;
    }

    /// <summary>Validates every clip of this library against <paramref name="assets"/> (see <see cref="ValidateProject(GameProject, IssueList, bool)"/>).</summary>
    public void Validate(AssetDatabase assets, IssueList issues)
    {
        var savedFile = issues.CurrentFile;
        var sizes = new Dictionary<string, (bool Ok, int W, int H)>(StringComparer.Ordinal);
        foreach (var clip in _all) ValidateClip(clip, assets, issues, sizes);
        issues.CurrentFile = savedFile;
    }

    /// <summary>Validates one clip against the asset database. Issues are attributed to the clip's file.</summary>
    public static void ValidateClip(AnimationClip clip, AssetDatabase assets, IssueList issues) =>
        ValidateClip(clip, assets, issues, new Dictionary<string, (bool, int, int)>(StringComparer.Ordinal));

    private static void ValidateClip(AnimationClip clip, AssetDatabase assets, IssueList issues, Dictionary<string, (bool Ok, int W, int H)> sizes)
    {
        issues.CurrentFile = clip.RelativePath;
        var what = $"Clip '{clip.Id}'";

        // Checks that also protect clips built in code (files are already checked by the parser).
        if (clip.Frames.Length == 0)
            issues.Error(AnimationIssueCodes.EmptyFrames, $"{what} has no frames.", "frames", "Add sprite-sheet cell indices, e.g. [0, 1, 2, 3].");
        if (!(float.IsFinite(clip.Fps) && clip.Fps > 0 && clip.Fps <= AnimationClip.MaxFps) && clip.Durations is null)
            issues.Error(AnimationIssueCodes.InvalidFps, $"{what} has fps {clip.Fps}; it must be greater than 0 and at most {AnimationClip.MaxFps}.", "fps", "Use a frame rate such as 8, 12 or 24.");
        if (clip.Durations is not null && clip.Durations.Length != clip.Frames.Length)
            issues.Error(AnimationIssueCodes.DurationsLengthMismatch, $"{what} has {clip.Durations.Length} durations but {clip.Frames.Length} frames.", "durations",
                "Give exactly one duration (in seconds) per frame, or remove \"durations\" to use \"fps\".");

        if (string.IsNullOrEmpty(clip.Texture))
        {
            issues.Error(IssueCodes.MissingField, $"{what} has no \"texture\".", "texture", "Set \"texture\" to the asset id of a sliced sprite sheet (see its .meta file).");
            return;
        }

        var entry = assets.Get(clip.Texture);
        if (entry is null)
        {
            var sheets = assets.Assets.Where(a => a.Type == AssetType.Texture && a.Meta.IsSpriteSheet).OrderBy(a => a.RelativePath, StringComparer.Ordinal)
                .Take(10).Select(a => $"'{a.Id}' ({a.RelativePath})").ToList();
            issues.Error(AnimationIssueCodes.ClipTextureMissing, $"{what} uses texture '{clip.Texture}', which does not exist.", "texture",
                sheets.Count > 0 ? $"Use the id of a sliced texture: {string.Join(", ", sheets)}."
                    : "Import the sprite sheet image into Assets/ and add a \"slice\" object to its .meta, then use the id from that .meta.");
            return;
        }
        if (entry.Type != AssetType.Texture)
        {
            issues.Error(AnimationIssueCodes.ClipTextureWrongType, $"{what} uses '{entry.RelativePath}' as its texture, but that asset is {entry.Type}, not Texture.", "texture",
                "Point \"texture\" at an image (png/jpg/bmp/tga) asset id.");
            return;
        }
        if (!entry.Meta.IsSpriteSheet)
        {
            issues.Error(AnimationIssueCodes.TextureNotSpriteSheet, $"{what} uses texture '{entry.RelativePath}', which is not sliced into sprite-sheet frames.", "texture",
                $"Add \"slice\": {{ \"width\": <cell px>, \"height\": <cell px> }} to '{entry.RelativePath}{EngineInfo.MetaExtension}'.");
            return;
        }

        if (!sizes.TryGetValue(entry.Id, out var size))
        {
            bool ok = ImageInfo.TryGetSize(entry.FullPath, out var w, out var h);
            size = (ok, w, h);
            sizes[entry.Id] = size;
        }
        if (!size.Ok)
        {
            issues.Warning(AnimationIssueCodes.TextureSizeUnknown, $"The pixel size of '{entry.RelativePath}' could not be read, so {what}'s frame indices were not checked.", "texture",
                "Make sure the image is a valid PNG, JPEG, BMP or TGA file.");
            return;
        }

        var meta = entry.Meta;
        int count = SpriteSheet.FrameCount(meta, size.W, size.H);
        var (cols, rows) = SpriteSheet.GridSize(meta, size.W, size.H);
        for (int i = 0; i < clip.Frames.Length; i++)
        {
            int f = clip.Frames[i];
            if (f >= 0 && f < count) continue;
            var hint = count == 0
                ? $"The {meta.SliceWidth}x{meta.SliceHeight} slice (margin {meta.SliceMargin}, spacing {meta.SliceSpacing}) does not fit in the {size.W}x{size.H} image; fix \"slice\" in '{entry.RelativePath}{EngineInfo.MetaExtension}'."
                : $"'{entry.RelativePath}' ({size.W}x{size.H} px, {meta.SliceWidth}x{meta.SliceHeight} cells, margin {meta.SliceMargin}, spacing {meta.SliceSpacing}) has {cols} column(s) x {rows} row(s) = {count} frames; use an index from 0 to {count - 1}.";
            issues.Error(AnimationIssueCodes.FrameOutOfRange, $"Frame {i} of {what} is {f}, but the sprite sheet only has {count} frame(s).", $"frames[{i}]", hint);
        }
    }

    /// <summary>
    /// Checks animation setups in a loaded scene: warns (<see cref="AnimationIssueCodes.AnimatorWithoutRenderer"/>)
    /// when a SpriteAnimator has no SpriteRenderer on the same object. Clip references are checked by the normal asset
    /// reference validation once <see cref="Indexer"/> is registered.
    /// </summary>
    public static void ValidateScene(Scene scene, IssueList issues)
    {
        for (int i = 0; i < scene.Objects.Count; i++)
        {
            var o = scene.Objects[i];
            for (int j = 0; j < o.Components.Count; j++)
            {
                if (o.Components[j] is not SpriteAnimator) continue;
                if (o.GetComponent<SpriteRenderer>() is not null) continue;
                issues.Warning(AnimationIssueCodes.AnimatorWithoutRenderer, $"SpriteAnimator on '{o.Name}' has no SpriteRenderer on the same object, so it has nothing to animate.",
                    Serialization.JsonPaths.Component(scene, i, j), "Add a SpriteRenderer component to this object, or remove the SpriteAnimator.");
            }
        }
    }
}
