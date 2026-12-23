using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.Drawings;
using Tessera.Projects;
using Tessera.Validation;

namespace Tessera.Editor.Drawings;

/// <summary>
/// The project's drawings while they are edited: the only place that changes them. Every edit can be undone. Saving writes the drawing
/// and the picture the game uses. Drawings are opened when they are needed.
/// </summary>
public sealed class DrawingStore
{
    private const int UndoSteps = 100;

    private sealed class OpenDrawing
    {
        public required Drawing Now;
        public required string Path;
        public long Version = 1, Saved = 1, Drafted;
        /// <summary>The costumes in the picture on disk, in order.</summary>
        public List<string> SavedCostumes = [];
        public readonly LinkedList<(string Text, Drawing State, long Version)> Undo = new();
        public readonly Stack<(string Text, Drawing State, long Version)> Redo = new();
        public string? Key;
        /// <summary>When the file was read or written, to notice when another program changes it.</summary>
        public DateTime FileTime;
        public readonly Dictionary<string, long> CostumeVersions = new(StringComparer.Ordinal);
        public long AllVersion = 1;
        public bool Changed => Version != Saved;
    }

    public sealed record Entry(string Id, string Name, string Texture, string Path);

    private readonly Dictionary<string, OpenDrawing> _open = new(StringComparer.Ordinal);
    private readonly HashSet<string> _drafts = new(StringComparer.OrdinalIgnoreCase);
    private List<Entry> _entries = [];
    private GameProject? _project;
    private long _lastVersion = 1;

    public GameProject? Project => _project;
    /// <summary>Every drawing of the project, opened or not.</summary>
    public IReadOnlyList<Entry> All => _entries;
    public bool IsDirty => _open.Values.Any(o => o.Changed);
    public bool IsChanged(string id) => _open.GetValueOrDefault(id)?.Changed == true;
    public bool CanUndo(string? id) => id is not null && _open.GetValueOrDefault(id)?.Undo.Count > 0;
    public bool CanRedo(string? id) => id is not null && _open.GetValueOrDefault(id)?.Redo.Count > 0;
    public string? UndoText(string? id) => id is null ? null : _open.GetValueOrDefault(id)?.Undo.Last?.Value.Text;

    /// <summary>A drawing was changed.</summary>
    public event Action<string>? Changed;
    /// <summary>Drawings were added, removed, renamed, saved or loaded.</summary>
    public event Action? ListChanged;
    /// <summary>Pictures were written, so what shows them must read them again.</summary>
    public event Action? PicturesSaved;
    /// <summary>Saving gave the costumes of a picture other numbers. The array says for each old number which one it is now, or -1 when it is gone.</summary>
    public event Action<string, int[]>? CostumesMoved;

    public void Attach(GameProject? project)
    {
        _project = project;
        _open.Clear();
        _drafts.Clear();
        Refresh();
    }

    /// <summary>Looks for files that were added or removed. Drawings with unsaved changes stay open, also when their file is gone.</summary>
    public void Refresh()
    {
        var other = new List<string>();
        _entries = _project is null ? [] : DrawingLibrary.Files(_project.RootPath)
            .Select(f => DrawingLibrary.ReadHeader(f.Full) is { } h ? new Entry(h.Id, h.Name, h.Texture, f.Relative) : null).OfType<Entry>().DistinctBy(e => e.Id).ToList();
        foreach (var (id, open) in _open.ToList())
        {
            if (_entries.FirstOrDefault(e => e.Id == id) is { } e) open.Path = e.Path;
            else if (!open.Changed) { _open.Remove(id); continue; }
            if (!open.Changed && open.FileTime != TimeOf(open.Path)) { _open.Remove(id); other.Add(id); continue; } // it was changed or renamed outside; read it again
            _entries.RemoveAll(x => x.Id == id);
            _entries.Add(new(id, open.Now.Name, open.Now.Texture, open.Path));
        }
        Sort();
        foreach (var id in other) Changed?.Invoke(id);
        ListChanged?.Invoke();
    }

    private DateTime TimeOf(string path) => File.GetLastWriteTimeUtc(_project!.FullPath(path));

    private void Sort() => _entries = _entries.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Opens a drawing. Returns null and writes to the log when it can't be read; the file is then left alone.</summary>
    public Drawing? Get(string? id)
    {
        if (id is null || _project is null) return null;
        if (_open.TryGetValue(id, out var open)) return open.Now;
        if (_entries.FirstOrDefault(e => e.Id == id) is not { } entry) return null;
        var issues = new IssueList();
        if (DrawingLibrary.Load(entry.Path, _project.FullPath(entry.Path), issues) is not { } d)
        {
            foreach (var i in issues.Items.Take(5)) Log.Error("drawing", $"{i} The file is not changed.");
            return null;
        }
        _open[id] = new OpenDrawing { Now = d, Path = entry.Path, SavedCostumes = d.Costumes.Select(c => c.Id).ToList(), FileTime = TimeOf(entry.Path) };
        if (_project.Assets.Get(d.Texture) is null) _open[id].Saved = 0; // its picture is missing; saving makes it again
        return d;
    }

    /// <summary>Changes when the costume does, for views that keep a picture of it.</summary>
    public long VersionOf(string id, string costume) => _open.GetValueOrDefault(id) is { } o ? Math.Max(o.AllVersion, o.CostumeVersions.GetValueOrDefault(costume)) : 0;

    // ------------------------------------------------------------------------------------------------ editing

    /// <summary>Changes a drawing as one undo step.</summary>
    /// <param name="id">The drawing.</param>
    /// <param name="text">What the step is called.</param>
    /// <param name="costume">The costume that changes, or null when it is the drawing itself or several.</param>
    /// <param name="edit">Makes the change.</param>
    /// <param name="key">Edits that follow each other with the same key are one step, such as all moves of one drag.</param>
    public void Edit(string id, string text, string? costume, Action<Drawing> edit, string? key = null)
    {
        if (_open.GetValueOrDefault(id) is not { } open) return;
        bool was = open.Changed;
        if (key is null || key != open.Key || open.Undo.Count == 0)
        {
            open.Undo.AddLast((text, open.Now.Clone(), open.Version));
            if (open.Undo.Count > UndoSteps) open.Undo.RemoveFirst();
        }
        open.Key = key;
        open.Redo.Clear();
        edit(open.Now);
        open.Version = ++_lastVersion;
        if (costume is null) open.AllVersion = open.Version; else open.CostumeVersions[costume] = open.Version;
        Rename(open);
        Changed?.Invoke(id);
        if (was != open.Changed) ListChanged?.Invoke();
    }

    /// <summary>The next edit is a step of its own, also with the same key.</summary>
    public void EndStep(string id) { if (_open.GetValueOrDefault(id) is { } o) o.Key = null; }

    private void Rename(OpenDrawing open)
    {
        int at = _entries.FindIndex(e => e.Id == open.Now.Id);
        if (at < 0 || _entries[at].Name == open.Now.Name) return;
        _entries[at] = _entries[at] with { Name = open.Now.Name };
        Sort();
        ListChanged?.Invoke();
    }

    public void Undo(string? id)
    {
        if (id is null || _open.GetValueOrDefault(id) is not { Undo.Last: { } last } open) return;
        open.Undo.RemoveLast();
        open.Redo.Push((last.Value.Text, open.Now, open.Version));
        Put(id, open, last.Value.State, last.Value.Version);
    }

    public void Redo(string? id)
    {
        if (id is null || _open.GetValueOrDefault(id) is not { } open || !open.Redo.TryPop(out var next)) return;
        open.Undo.AddLast((next.Text, open.Now, open.Version));
        Put(id, open, next.State, next.Version);
    }

    private void Put(string id, OpenDrawing open, Drawing state, long version)
    {
        bool was = open.Changed;
        open.Key = null;
        open.Now = state;
        open.Version = version;
        open.AllVersion = ++_lastVersion;
        Rename(open);
        Changed?.Invoke(id);
        if (was != open.Changed) ListChanged?.Invoke();
    }

    // ------------------------------------------------------------------------------------------------ making and removing

    /// <summary>Adds a drawing to the project and writes its files. Returns null when that failed.</summary>
    public Drawing? Add(Drawing d)
    {
        if (_project is null) return null;
        if (_entries.Any(e => string.Equals(e.Name, d.Name, StringComparison.OrdinalIgnoreCase)))
        {
            int n = 2;
            while (_entries.Any(e => string.Equals(e.Name, $"{d.Name} {n}", StringComparison.OrdinalIgnoreCase))) n++;
            d.Name = $"{d.Name} {n}";
        }
        var stem = FileStem(d.Name);
        var path = $"{Drawing.Folder}/{stem}{Drawing.FileExtension}";
        for (int n = 2; File.Exists(_project.FullPath(path)) || _entries.Any(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase)); n++) path = $"{Drawing.Folder}/{stem}{n}{Drawing.FileExtension}";
        d.RelativePath = path;
        var open = _open[d.Id] = new OpenDrawing { Now = d, Path = path, Saved = 0 };
        _entries.Add(new(d.Id, d.Name, d.Texture, path));
        Sort();
        if (!Write([open])) return d; // it stays open with its changes
        return d;
    }

    public Drawing? Duplicate(string id)
    {
        if (Get(id) is not { } d) return null;
        var copy = new Drawing { Name = d.Name + " copy", Width = d.Width, Height = d.Height, Crisp = d.Crisp, Origin = d.Origin };
        copy.Costumes.AddRange(d.Costumes.Select(c => c.Copy(c.Name)));
        return Add(copy);
    }

    /// <summary>Deletes a drawing. Its picture stays, so nothing in the game changes; a copy of the drawing stays in the project's backup folder.</summary>
    public bool Delete(string id)
    {
        if (_project is null || _entries.FirstOrDefault(e => e.Id == id) is not { } entry) return false;
        try
        {
            var path = _project.FullPath(entry.Path);
            if (File.Exists(path))
            {
                var to = Path.Combine(_project.BackupPath, "Deleted", DateTime.Now.ToString("yyyyMMdd-HHmmss-") + Path.GetFileName(path));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(path, to, true);
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("drawing", $"Could not delete {entry.Path}: {ex.Message}"); return false; }
        _open.Remove(id);
        _entries.RemoveAll(e => e.Id == id);
        _project.Assets.Refresh(new IssueList(), createMissingMeta: false);
        Log.Info("drawing", $"Deleted {entry.Path}. A copy is in {Path.GetRelativePath(_project.RootPath, _project.BackupPath)}.");
        ListChanged?.Invoke();
        return true;
    }

    private static string FileStem(string name)
    {
        var file = new string(name.Where(c => char.IsLetterOrDigit(c) || c is '_' or '-').ToArray());
        return file.Length == 0 ? "Drawing" : file.Length > 60 ? file[..60] : file;
    }

    // ------------------------------------------------------------------------------------------------ saving

    /// <summary>Writes all changed drawings and their pictures. Returns false if one could not be written; it then stays changed.</summary>
    public bool SaveAll()
    {
        // A drawing whose picture is missing, such as after copying its file, gets a new one.
        foreach (var e in _entries.Where(e => !_open.ContainsKey(e.Id) && _project?.Assets.Get(e.Texture) is null).ToList()) Get(e.Id);
        return Write(_open.Values.Where(o => o.Changed).ToList());
    }

    private bool Write(List<OpenDrawing> drawings)
    {
        if (_project is null) return true;
        bool ok = true;
        var moved = new List<(string, int[])>();
        foreach (var open in drawings)
        {
            var d = open.Now;
            try
            {
                if (DrawingRenderer.Sheet(d) is not { } sheet)
                    throw new IOException($"{d.Costumes.Count} costumes of {d.Width} x {d.Height} pixels don't fit in one picture of {SheetLayout.MaxSheet} x {SheetLayout.MaxSheet}. Use fewer costumes or a smaller canvas");
                // The drawing first: the picture can always be made again from it.
                SafeFile.WriteAllText(_project.FullPath(open.Path), DrawingFormat.Serialize(d), _project.BackupPath);
                WritePicture(d, DrawingRenderer.Encode(sheet.Image));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                ok = false;
                Log.Error("drawing", $"Could not save {open.Path}: {ex.Message}. The drawing stays open with its changes.");
                continue;
            }
            open.Saved = open.Version;
            open.FileTime = TimeOf(open.Path);
            open.Key = null;
            Log.Info("drawing", $"Saved {open.Path}");
            var ids = d.Costumes.Select(c => c.Id).ToList();
            var map = open.SavedCostumes.Select(c => ids.IndexOf(c)).ToArray();
            if (map.Where((to, from) => to != from).Any()) moved.Add((d.Texture, map));
            open.SavedCostumes = ids;
        }
        if (drawings.Count > 0) _project.Assets.Refresh(new IssueList(), createMissingMeta: false);
        foreach (var (texture, map) in moved) CostumesMoved?.Invoke(texture, map);
        ListChanged?.Invoke();
        if (drawings.Count > 0) PicturesSaved?.Invoke();
        return ok;
    }

    private void WritePicture(Drawing d, byte[] png)
    {
        var known = _project!.Assets.Get(d.Texture);
        var path = known?.RelativePath;
        if (path is null)
        {
            var stem = FileStem(d.Name);
            path = $"Assets/Drawings/{stem}.png";
            for (int n = 2; File.Exists(_project.FullPath(path)); n++) path = $"Assets/Drawings/{stem}{n}.png";
        }
        var full = _project.FullPath(path);
        var meta = new AssetMeta
        {
            Id = d.Texture, Type = AssetType.Texture, SliceWidth = d.Width, SliceHeight = d.Height, Costumes = d.Costumes.Select(c => c.Name).ToList(),
            Filter = known?.Meta.Filter ?? (d.Crisp ? TextureFilter.Point : TextureFilter.Linear), PixelsPerUnit = known?.Meta.PixelsPerUnit ?? (d.Crisp ? 16 : 100),
        }.Replacing(known?.Meta);
        SafeFile.WriteAllBytes(full, png, _project.BackupPath);
        SafeFile.WriteAllText(full + EngineInfo.MetaExtension, meta.Serialize(), _project.BackupPath);
        if (known is null) _project.Assets.Refresh(new IssueList(), createMissingMeta: false); // the next drawing must see this file
    }

    public void DiscardChanges()
    {
        foreach (var id in _open.Where(o => o.Value.Changed).Select(o => o.Key).ToList()) _open.Remove(id);
        Refresh();
    }

    // ------------------------------------------------------------------------------------------------ drafts

    public void SaveDrafts(DraftStore drafts)
    {
        foreach (var open in _open.Values)
        {
            if (!open.Changed) { if (_drafts.Remove(open.Path)) drafts.Clear(open.Path); }
            else if (open.Drafted != open.Version)
            {
                drafts.Save(open.Path, DrawingFormat.Serialize(open.Now));
                open.Drafted = open.Version;
                _drafts.Add(open.Path);
            }
        }
    }

    /// <summary>Puts a recovered draft back as an unsaved edit that can be undone. Returns false if it cannot be read.</summary>
    public bool RestoreDraft(Draft draft)
    {
        if (DrawingFormat.Deserialize(draft.Text, new IssueList()) is not { } d) return false;
        d.RelativePath = draft.RelativePath;
        if (Get(d.Id) is null)
        {
            _open[d.Id] = new OpenDrawing { Now = d, Path = draft.RelativePath, Saved = 0 };
            _entries.RemoveAll(e => e.Id == d.Id);
            _entries.Add(new(d.Id, d.Name, d.Texture, draft.RelativePath));
            Sort();
        }
        else
        {
            var open = _open[d.Id];
            open.Undo.AddLast(("Recover autosave", open.Now, open.Version));
            Put(d.Id, open, d, ++_lastVersion);
        }
        _drafts.Add(draft.RelativePath);
        ListChanged?.Invoke();
        return true;
    }
}
