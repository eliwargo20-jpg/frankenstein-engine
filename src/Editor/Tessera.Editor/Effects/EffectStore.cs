using Tessera.Core;
using Tessera.Debugging;
using Tessera.Editor.ProjectManager;
using Tessera.Particles;
using Tessera.Projects;
using Tessera.Validation;

namespace Tessera.Editor.Effects;

/// <summary>
/// The project's particle effects while they are edited: the only place that changes them. The Effects workspace, the
/// Inspector and the scene view all show this, so an edit in one is at once visible in the others. Every edit can be undone;
/// files are written only by <see cref="SaveAll()"/> (and when an effect is made).
/// </summary>
public sealed class EffectStore
{
    private sealed class OpenEffect
    {
        public required string Path;
        public required string Now;
        public required string Saved;
        public readonly UndoStack Undo = new() { Capacity = 300 };
        public bool Changed => Now != Saved;
    }

    private readonly Dictionary<string, OpenEffect> _open = new(StringComparer.Ordinal);
    private readonly HashSet<string> _drafted = new(StringComparer.OrdinalIgnoreCase);
    private GameProject? _project;

    /// <summary>The effects as they are now, with unsaved changes. <see cref="ParticleEffectLibrary.Revision"/> goes up with every edit.</summary>
    public ParticleEffectLibrary Library { get; private set; } = new();
    public GameProject? Project => _project;
    /// <summary>Problems of effect files that could not be opened. Those files are left alone.</summary>
    public IReadOnlyList<ValidationIssue> LoadProblems { get; private set; } = [];

    /// <summary>An effect was changed. The second value is who changed it, so an editor does not rebuild itself while it is used.</summary>
    public event Action<string, object?>? Changed;
    /// <summary>Effects were added, removed, renamed, saved or loaded.</summary>
    public event Action? ListChanged;

    public IEnumerable<ParticleEffect> All => Library.All.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase);
    public ParticleEffect? Get(string? id) => Library.Get(id);
    public bool IsDirty => _open.Values.Any(o => o.Changed);
    public bool IsChanged(string id) => _open.GetValueOrDefault(id)?.Changed == true;
    public bool CanUndo(string? id) => id is not null && _open.GetValueOrDefault(id)?.Undo.CanUndo == true;
    public bool CanRedo(string? id) => id is not null && _open.GetValueOrDefault(id)?.Undo.CanRedo == true;

    public void Attach(GameProject? project)
    {
        _project = project;
        _open.Clear();
        _drafted.Clear();
        var issues = new IssueList();
        Library = project is null ? new() : ParticleEffectLibrary.Load(project.RootPath, issues);
        LoadProblems = issues.Items.Where(i => i.Severity == IssueSeverity.Error).ToList();
        foreach (var i in LoadProblems) Log.Warn("effects", $"{i} The file is not changed.");
        foreach (var e in Library.All) _open[e.Id] = new OpenEffect { Path = e.RelativePath!, Now = e.Serialize(), Saved = e.Serialize() };
        ListChanged?.Invoke();
    }

    // ------------------------------------------------------------------------------------------------ editing

    /// <summary>Changes an effect. Edits with the same <paramref name="coalesceKey"/> shortly after each other become one undo step.</summary>
    public void Edit(string id, string description, Action<ParticleEffect> edit, object? source = null, string? coalesceKey = null)
    {
        if (Get(id) is not { } e || _open.GetValueOrDefault(id) is not { } open) return;
        var name = e.Name;
        edit(e);
        var now = e.Serialize();
        if (now == open.Now) return;
        open.Undo.Push(new UndoStep(description, open.Now, now), coalesceKey);
        bool was = open.Changed;
        open.Now = now;
        Library.Put(e);
        Changed?.Invoke(id, source);
        if (was != open.Changed || name != e.Name) ListChanged?.Invoke();
    }

    public void Undo(string? id) { if (id is not null && _open.GetValueOrDefault(id) is { } o && o.Undo.Undo() is { } s) Replace(id, o, s.Before); }
    public void Redo(string? id) { if (id is not null && _open.GetValueOrDefault(id) is { } o && o.Undo.Redo() is { } s) Replace(id, o, s.After); }

    private bool Replace(string id, OpenEffect open, string text)
    {
        if (ParticleEffect.Deserialize(text, new IssueList()) is not { } e || e.Id != id) return false;
        e.RelativePath = open.Path;
        open.Now = e.Serialize();
        Library.Put(e);
        Changed?.Invoke(id, null);
        ListChanged?.Invoke();
        return true;
    }

    // ------------------------------------------------------------------------------------------------ making and removing

    /// <summary>Adds effects to the project, such as those of a preset, and writes their files. They get new ids, and names that are still free. Returns the first one.</summary>
    public ParticleEffect? Add(IReadOnlyList<ParticleEffect> effects, string? name = null)
    {
        if (_project is null || effects.Count == 0) return null;
        var ids = effects.ToDictionary(e => e.Id, e => Ids.New());
        ParticleEffect? first = null;
        foreach (var original in effects)
        {
            var e = original.Clone(ids[original.Id]);
            e.Name = FreeName(original == effects[0] && name is not null ? name : original.Name);
            foreach (var s in e.SubEffects.Effects) if (s.Effect.Id is { } sub && ids.TryGetValue(sub, out var now)) s.Effect = new AssetRef(now);
            e.RelativePath = FreePath(e.Name);
            _open[e.Id] = new OpenEffect { Path = e.RelativePath, Now = e.Serialize(), Saved = "" };
            Library.Put(e);
            first ??= e;
        }
        SaveAll(ids.Values);
        return first;
    }

    public ParticleEffect? Duplicate(string id) => Get(id) is { } e ? Add([e], e.Name) : null;

    /// <summary>Renames an effect. Its id and file stay the same, so nothing that uses it breaks.</summary>
    public void Rename(string id, string name)
    {
        if ((name = name.Trim()).Length > 0) Edit(id, "Rename effect", e => e.Name = name);
    }

    /// <summary>Deletes an effect's file. A copy stays in the project's backup folder.</summary>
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("effects", $"Could not delete {open.Path}: {ex.Message}"); return false; }
        _open.Remove(id);
        Library.Remove(id);
        _project.Assets.Refresh(new IssueList(), createMissingMeta: false);
        Log.Info("effects", $"Deleted {open.Path}. A copy is in {Path.GetRelativePath(_project.RootPath, _project.BackupPath)}.");
        ListChanged?.Invoke();
        return true;
    }

    private string FreeName(string name)
    {
        var free = name;
        for (int n = 2; Library.All.Any(e => string.Equals(e.Name, free, StringComparison.OrdinalIgnoreCase)); n++) free = $"{name} {n}";
        return free;
    }

    private string FreePath(string name)
    {
        var file = new string(name.Where(c => char.IsLetterOrDigit(c) || c is '_' or '-').ToArray());
        if (file.Length == 0) file = "Effect";
        string At(string suffix) => $"{ParticleEffect.Folder}/{file}{suffix}{ParticleEffect.FileExtension}";
        var path = At("");
        for (int n = 2; _open.Values.Any(o => string.Equals(o.Path, path, StringComparison.OrdinalIgnoreCase)) || File.Exists(_project!.FullPath(path)); n++) path = At(n.ToString());
        return path;
    }

    // ------------------------------------------------------------------------------------------------ saving

    /// <summary>Writes all changed effects. Returns false if one could not be written; it then stays changed.</summary>
    public bool SaveAll() => SaveAll(_open.Keys);

    private bool SaveAll(IEnumerable<string> ids)
    {
        if (_project is null) return true;
        bool ok = true, wrote = false;
        foreach (var open in ids.ToList().Select(id => _open[id]).Where(o => o.Changed))
        {
            try
            {
                SafeFile.WriteAllText(_project.FullPath(open.Path), open.Now, _project.BackupPath);
                open.Saved = open.Now;
                wrote = true;
                Log.Info("effects", $"Saved {open.Path}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ok = false;
                Log.Error("effects", $"Could not save {open.Path}: {ex.Message}. The effect stays open with its changes.");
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
        if (ParticleEffect.Deserialize(draft.Text, new IssueList()) is not { } e) return false;
        if (!_open.TryGetValue(e.Id, out var open)) _open[e.Id] = open = new OpenEffect { Path = draft.RelativePath, Now = "", Saved = "" };
        else open.Undo.Push(new UndoStep("Recover autosave", open.Now, e.Serialize()), null);
        _drafted.Add(draft.RelativePath);
        return Replace(e.Id, open, draft.Text);
    }
}
