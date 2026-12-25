using Tessera.Animation;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.Editor.ProjectManager;
using Tessera.Projects;
using Tessera.Rendering2D;
using Tessera.Validation;

namespace Tessera.Editor.Animations;

/// <summary>
/// The project's animation clips while they are edited: the only place that changes them. Every edit can be undone; files are
/// written only by <see cref="SaveAll()"/> (and when a clip is made).
/// </summary>
public sealed class AnimationStore
{
    private sealed class OpenClip
    {
        public required AnimationClip Clip;
        public required string Path;
        public required string Now;
        public required string Saved;
        public readonly UndoStack<string> Undo = new() { Capacity = 300 };
        public bool Changed => Now != Saved;
    }

    private readonly Dictionary<string, OpenClip> _open = new(StringComparer.Ordinal);
    private readonly HashSet<string> _drafted = new(StringComparer.OrdinalIgnoreCase);
    private GameProject? _project;

    public GameProject? Project => _project;
    /// <summary>Problems of clip files that could not be opened. Those files are left alone.</summary>
    public IReadOnlyList<ValidationIssue> LoadProblems { get; private set; } = [];

    /// <summary>A clip was changed.</summary>
    public event Action<string>? Changed;
    /// <summary>Clips were added, removed, renamed, saved or loaded.</summary>
    public event Action? ListChanged;

    public IEnumerable<AnimationClip> All => _open.Values.Select(o => o.Clip).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase);
    public AnimationClip? Get(string? id) => id is null ? null : _open.GetValueOrDefault(id)?.Clip;
    public string? PathOf(string id) => _open.GetValueOrDefault(id)?.Path;
    public bool IsDirty => _open.Values.Any(o => o.Changed);
    public bool IsChanged(string id) => _open.GetValueOrDefault(id)?.Changed == true;
    public bool CanUndo(string? id) => id is not null && _open.GetValueOrDefault(id)?.Undo.CanUndo == true;
    public bool CanRedo(string? id) => id is not null && _open.GetValueOrDefault(id)?.Undo.CanRedo == true;

    /// <summary>Every event name used in the project.</summary>
    public IReadOnlyList<string> EventNames =>
        All.SelectMany(c => c.Events).Select(e => e.Name).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();

    public void Attach(GameProject? project)
    {
        _project = project;
        _open.Clear();
        _drafted.Clear();
        LoadProblems = [];
        Refresh();
    }

    /// <summary>Reads the files again, after some were added, renamed or removed. Unsaved changes are kept, also when their file is gone.</summary>
    public void Refresh()
    {
        var issues = new IssueList();
        var files = _project is null ? new() : AnimationLibrary.Load(_project.RootPath, issues);
        LoadProblems = issues.Items.Where(i => i.Severity == IssueSeverity.Error).ToList();
        foreach (var i in LoadProblems) Log.Warn("animation", $"{i} The file is not changed.");
        foreach (var gone in _open.Where(o => !o.Value.Changed && files.Get(o.Key) is null).Select(o => o.Key).ToList()) _open.Remove(gone);
        foreach (var clip in files.All)
        {
            var text = clip.Serialize();
            if (_open.TryGetValue(clip.Id, out var open) && (open.Changed || open.Saved == text))
            {
                open.Path = clip.RelativePath!;
                open.Saved = text;
            }
            else _open[clip.Id] = new OpenClip { Clip = clip, Path = clip.RelativePath!, Now = text, Saved = text };
        }
        ListChanged?.Invoke();
    }

    // ------------------------------------------------------------------------------------------------ editing

    /// <summary>Changes a clip. Edits with the same <paramref name="coalesceKey"/> shortly after each other become one undo step.</summary>
    public void Edit(string id, string description, Action<AnimationClip> edit, string? coalesceKey = null)
    {
        if (_open.GetValueOrDefault(id) is not { } open) return;
        var name = open.Clip.Name;
        edit(open.Clip);
        var now = open.Clip.Serialize();
        if (now == open.Now) return;
        open.Undo.Push(new UndoStep<string>(description, open.Now, now), coalesceKey);
        bool was = open.Changed;
        open.Now = now;
        Changed?.Invoke(id);
        if (was != open.Changed || name != open.Clip.Name) ListChanged?.Invoke();
    }

    public void Undo(string? id) { if (id is not null && _open.GetValueOrDefault(id) is { } o && o.Undo.Undo() is { } s) Replace(id, o, s.Before); }
    public void Redo(string? id) { if (id is not null && _open.GetValueOrDefault(id) is { } o && o.Undo.Redo() is { } s) Replace(id, o, s.After); }

    private bool Replace(string id, OpenClip open, string text)
    {
        if (AnimationClip.Deserialize(text, new IssueList()) is not { } clip || clip.Id != id) return false;
        open.Clip = clip;
        open.Now = clip.Serialize();
        Changed?.Invoke(id);
        ListChanged?.Invoke();
        return true;
    }

    // ------------------------------------------------------------------------------------------------ pictures

    /// <summary>The project's pictures.</summary>
    public IReadOnlyList<AssetEntry> Pictures =>
        _project?.Assets.Assets.Where(a => a.Type == AssetType.Texture).OrderBy(a => a.RelativePath, StringComparer.OrdinalIgnoreCase).ToList() ?? [];

    /// <summary>The picture with that id, or null.</summary>
    public AssetEntry? Picture(string? id) => _project?.Assets.Get(id) is { Type: AssetType.Texture } a ? a : null;

    /// <summary>How many frames the picture is cut into. 0 when it is not cut or can't be read.</summary>
    public int CellCount(string? texture) =>
        Picture(texture) is { } p && p.Meta.IsSpriteSheet && ImageInfo.TryGetSize(p.FullPath, out var w, out var h) ? SpriteSheet.FrameCount(p.Meta, w, h) : 0;

    /// <summary>Cuts a picture into frames, for everything that uses it. Returns what went wrong, or null.</summary>
    public string? Cut(AssetEntry picture, AssetMeta cut)
    {
        if (_project is null) return "No project is open.";
        var meta = picture.Meta;
        if (meta.Costumes.Count > 0) return "This picture was made in Draw, and every costume is a frame. Change it there.";
        var next = new AssetMeta
        {
            Id = meta.Id, Type = meta.Type, Filter = meta.Filter, PixelsPerUnit = meta.PixelsPerUnit,
            SliceWidth = cut.SliceWidth, SliceHeight = cut.SliceHeight, SliceMargin = cut.SliceMargin, SliceSpacing = cut.SliceSpacing, Costumes = meta.Costumes,
        }.Replacing(meta);
        try { SafeFile.WriteAllText(picture.FullPath + EngineInfo.MetaExtension, next.Serialize(), _project.BackupPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("animation", $"Could not save how {picture.RelativePath} is cut: {ex.Message}");
            return $"Could not save it: {ex.Message}";
        }
        (meta.SliceWidth, meta.SliceHeight, meta.SliceMargin, meta.SliceSpacing) = (next.SliceWidth, next.SliceHeight, next.SliceMargin, next.SliceSpacing);
        Log.Info("animation", $"Cut {picture.RelativePath} into frames of {next.SliceWidth} x {next.SliceHeight} pixels.");
        return null;
    }

    // ------------------------------------------------------------------------------------------------ making and removing

    /// <summary>Makes a clip from a picture and writes its file. It starts with all frames of a small sheet, or the first one of a big sheet.</summary>
    public AnimationClip? Create(AssetEntry picture)
    {
        int cells = CellCount(picture.Id);
        return Add(new AnimationClip
        {
            Name = Path.GetFileNameWithoutExtension(picture.FileName), Texture = picture.Id,
            Frames = Enumerable.Range(0, cells is > 0 and <= 16 ? cells : 1).ToArray(),
        });
    }

    public AnimationClip? Duplicate(string id) => Get(id) is { } c ? Add(c) : null;

    private AnimationClip? Add(AnimationClip original)
    {
        if (_project is null) return null;
        var name = original.Name;
        for (int n = 2; _open.Values.Any(o => string.Equals(o.Clip.Name, name, StringComparison.OrdinalIgnoreCase)); n++) name = $"{original.Name} {n}";
        var clip = original.Clone(FreeId(name));
        clip.Name = name;
        var open = _open[clip.Id] = new OpenClip { Clip = clip, Path = FreePath(name), Now = clip.Serialize(), Saved = "" };
        Save([open]);
        return clip;
    }

    /// <summary>Renames a clip. Its id and file stay the same, so objects and blocks that use the id go on working.</summary>
    public void Rename(string id, string name)
    {
        if ((name = name.Trim()).Length > 0) Edit(id, "Rename animation", c => c.Name = name);
    }

    /// <summary>Deletes a clip's file. A copy stays in the project's backup folder.</summary>
    public bool Delete(string id)
    {
        if (_project is null || _open.GetValueOrDefault(id) is not { } open) return false;
        try
        {
            var path = _project.FullPath(open.Path);
            if (File.Exists(path))
            {
                SafeFile.WriteAllText(Path.Combine(_project.BackupPath, "Deleted", DateTime.Now.ToString("yyyyMMdd-HHmmss-") + Path.GetFileName(path)), open.Now);
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("animation", $"Could not delete {open.Path}: {ex.Message}"); return false; }
        _open.Remove(id);
        _project.Assets.Refresh(new IssueList(), createMissingMeta: false);
        Log.Info("animation", $"Deleted {open.Path}. A copy is in {Path.GetRelativePath(_project.RootPath, _project.BackupPath)}.");
        ListChanged?.Invoke();
        return true;
    }

    /// <summary>An id people can read in blocks, such as "hero-run".</summary>
    private string FreeId(string name)
    {
        var words = new string(name.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray()).Split('-', StringSplitOptions.RemoveEmptyEntries);
        var stem = string.Join('-', words);
        if (stem.Length == 0) stem = "animation";
        if (stem.Length > 50) stem = stem[..50].TrimEnd('-');
        var id = stem;
        for (int n = 2; _open.ContainsKey(id) || _project!.Assets.Get(id) is not null; n++) id = $"{stem}-{n}";
        return id;
    }

    private string FreePath(string name)
    {
        var file = new string(name.Where(c => char.IsLetterOrDigit(c) || c is '_' or '-').ToArray());
        if (file.Length == 0) file = "Animation";
        string At(string suffix) => $"{AnimationLibrary.AnimationsFolder}/{file}{suffix}{AnimationClip.FileExtension}";
        var path = At("");
        for (int n = 2; _open.Values.Any(o => string.Equals(o.Path, path, StringComparison.OrdinalIgnoreCase)) || File.Exists(_project!.FullPath(path)); n++) path = At(n.ToString());
        return path;
    }

    // ------------------------------------------------------------------------------------------------ saving

    /// <summary>Writes all changed clips. Returns false if one could not be written; it then stays changed.</summary>
    public bool SaveAll() => Save(_open.Values);

    private bool Save(IEnumerable<OpenClip> clips)
    {
        if (_project is null) return true;
        bool ok = true, wrote = false;
        foreach (var open in clips.Where(o => o.Changed).ToList())
        {
            try
            {
                SafeFile.WriteAllText(_project.FullPath(open.Path), open.Now, _project.BackupPath);
                open.Saved = open.Now;
                wrote = true;
                Log.Info("animation", $"Saved {open.Path}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ok = false;
                Log.Error("animation", $"Could not save {open.Path}: {ex.Message}. The animation stays open with its changes.");
            }
        }
        if (wrote) _project.Assets.Refresh(new IssueList(), createMissingMeta: false);
        ListChanged?.Invoke();
        return ok;
    }

    public void DiscardChanges()
    {
        foreach (var (id, open) in _open.Where(o => o.Value.Changed).ToList())
            if (open.Saved.Length > 0) Replace(id, open, open.Saved);
    }

    public void SaveDrafts(DraftStore drafts)
    {
        foreach (var open in _open.Values)
        {
            if (open.Changed) { drafts.Save(open.Path, open.Now); _drafted.Add(open.Path); }
            else if (_drafted.Remove(open.Path)) drafts.Clear(open.Path);
        }
    }

    /// <summary>Puts a recovered draft back as an unsaved edit that can be undone. Returns false if it cannot be read.</summary>
    public bool RestoreDraft(Draft draft)
    {
        if (AnimationClip.Deserialize(draft.Text, new IssueList()) is not { } clip) return false;
        if (!_open.TryGetValue(clip.Id, out var open)) _open[clip.Id] = open = new OpenClip { Clip = clip, Path = draft.RelativePath, Now = "", Saved = "" };
        else open.Undo.Push(new UndoStep<string>("Recover autosave", open.Now, clip.Serialize()), null);
        _drafted.Add(draft.RelativePath);
        return Replace(clip.Id, open, draft.Text);
    }
}
